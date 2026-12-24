using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using NebulaLauncher.Application.Catalog;
using NebulaLauncher.Application.Contracts;
using NebulaLauncher.Core.Models;
using NebulaLauncher.Infrastructure.Windows.Shell;

namespace NebulaLauncher.Infrastructure.Windows.Persistence;

public sealed class ZipLauncherBackup(ShellStaWorker worker, IApplicationIconProvider icons, string dataRoot, ILauncherStore store) : ILauncherBackup
{
    private const long MaximumArchiveBytes = 256L * 1024 * 1024;
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };
    private static readonly Regex EntryName = new(@"\A(manifest\.json|links/[0-9A-F]{64}\.(lnk|url)|icons/[0-9A-F]{64}\.ico|custom-icons/[0-9A-F]{64}\.png)\z", RegexOptions.CultureInvariant);

    public async Task<IReadOnlyList<string>> ExportAsync(string path, LauncherBackupSnapshot snapshot, CancellationToken cancellationToken)
    {
        BackupCatalogMerge.Validate(snapshot);
        var payloads = new Dictionary<string, byte[]>(StringComparer.Ordinal); var links = new List<BackupLink>(); var warnings = new List<string>();
        var customIcons = new List<BackupCustomIcon>(); var customizations = new List<UserCustomization>();
        var customIconStore = new WindowsCustomIconStore(dataRoot);
        var staging = ResolveOwnedPath(dataRoot, Path.Combine(dataRoot, "backup-staging", Guid.NewGuid().ToString("N")));
        Directory.CreateDirectory(staging); staging = ResolveOwnedPath(dataRoot, staging);
        var owned = new List<string>();
        try
        {
            foreach (var item in snapshot.Catalog.Items)
            {
                cancellationToken.ThrowIfCancellationRequested();
                // The manifest already contains the portable AUMID; no versioned package file or Explorer wrapper belongs in a backup.
                if (RegisteredApplicationIdentity.TryGetAppId(item.Target, out _)) continue;
                try
                {
                    var identity = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(item.Id)));
                    var protocol = item.Target.Kind == LaunchTargetKind.Uri || Path.GetExtension(item.Target.Value).Equals(".url", StringComparison.OrdinalIgnoreCase);
                    var entry = "links/" + identity + (protocol ? ".url" : ".lnk");
                    var temporary = ResolveOwnedPath(dataRoot, Path.Combine(staging, identity + Path.GetExtension(entry))); owned.Add(temporary);
                    await worker.RunAsync(() => { WriteLink(item, temporary, protocol); return true; }, cancellationToken);
                    payloads.Add(entry, await File.ReadAllBytesAsync(temporary, cancellationToken));
                    string? iconEntry = null;
                    try
                    {
                        if (await icons.GetIconAsync(item.Target, cancellationToken) is { } png)
                        { iconEntry = "icons/" + identity + ".ico"; payloads.Add(iconEntry, MakeIco(png)); }
                    }
                    catch (Exception exception) when (exception is not OperationCanceledException) { warnings.Add(item.Name + "：未备份独立图标，将使用正常图标后备。"); }
                    links.Add(new(item.Id, entry, iconEntry));
                }
                catch (Exception exception) when (exception is not OperationCanceledException)
                { warnings.Add(item.Name + "：入口暂不能封装，保留原路径与配置。" + exception.Message); }
            }
            foreach (var row in snapshot.Customizations)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (row.CustomIconPath is null) { customizations.Add(row); continue; }
                var converted = row with { CustomIconPath = null };
                try
                {
                    if (snapshot.Catalog.Items.Any(i => i.Id == row.ItemId) && await customIconStore.ReadAsync(row.CustomIconPath, cancellationToken) is { } png)
                    {
                        var entry = "custom-icons/" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(row.ItemId))) + ".png";
                        payloads.Add(entry, png); customIcons.Add(new(row.ItemId, entry)); converted = row with { CustomIconPath = entry };
                    }
                    else warnings.Add(row.ItemId + "：自定义图标不可用，将使用原图标。");
                }
                catch (Exception exception) when (exception is not OperationCanceledException)
                { warnings.Add(row.ItemId + "：自定义图标未能备份，将使用原图标。"); }
                customizations.Add(converted);
            }
            var manifest = new BackupManifest(1, snapshot.Catalog, customizations, links, warnings) { CustomIcons = customIcons };
            payloads.Add("manifest.json", JsonSerializer.SerializeToUtf8Bytes(manifest, JsonOptions));
            if (payloads.Count > 20000 || payloads.Any(p => p.Value.LongLength > (p.Key == "manifest.json" ? 16 : 8) * 1024L * 1024) ||
                payloads.Values.Sum(p => p.LongLength) > MaximumArchiveBytes)
                throw new InvalidDataException("备份数据超过当前格式支持的大小，请减少待备份项目。");
            var destination = Path.GetFullPath(path); Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
            var temporaryZip = destination + ".tmp-" + Guid.NewGuid().ToString("N");
            try
            {
                using (var file = File.Create(temporaryZip))
                using (var zip = new ZipArchive(file, ZipArchiveMode.Create))
                    foreach (var (name, bytes) in payloads)
                    { cancellationToken.ThrowIfCancellationRequested(); using var stream = zip.CreateEntry(name, CompressionLevel.Optimal).Open(); stream.Write(bytes); }
                if (new FileInfo(temporaryZip).Length > MaximumArchiveBytes) throw new InvalidDataException("备份超过当前格式支持的 256 MiB，请减少图标数据。");
                cancellationToken.ThrowIfCancellationRequested(); File.Move(temporaryZip, destination, true);
            }
            finally { if (File.Exists(temporaryZip)) File.Delete(temporaryZip); }
            return warnings;
        }
        finally { Cleanup(owned, staging); }
    }

    private static void WriteLink(LauncherItem item, string path, bool protocol)
    {
        var target = item.Target; ShortcutMetadata metadata;
        if (target.Kind == LaunchTargetKind.Shortcut)
        {
            if (!File.Exists(target.Value)) throw new FileNotFoundException("快捷方式文件不存在。");
            metadata = WindowsShortcutInspector.Read(target.Value);
            try { metadata = ManagedShortcutImporter.ResolveTarget(target.Value); } catch (IOException) { }
            if (metadata.TargetPath.Length == 0 && !protocol) { File.Copy(target.Value, path); return; }
        }
        else metadata = new(target.Value, target.Arguments ?? "", WorkingDirectory: target.WorkingDirectory ?? "");
        if (protocol)
        {
            if (metadata.TargetPath.Any(char.IsControl)) throw new InvalidDataException("协议格式无效。");
            File.WriteAllText(path, $"[InternetShortcut]\r\nURL={metadata.TargetPath}\r\n", Encoding.Unicode);
        }
        else WindowsShortcutInspector.CreateLink(path, metadata, target.Kind == LaunchTargetKind.Shortcut ? target.Value : null);
    }

    public Task<BackupPreview> InspectAsync(string path, CancellationToken cancellationToken) => Task.Run(() =>
    {
        var archive = ReadArchive(path, cancellationToken);
        return new BackupPreview(Path.GetFullPath(path), archive.Digest, archive.Manifest);
    }, cancellationToken);

    public async Task<BackupImportResult> ImportAsync(BackupPreview preview, LauncherBackupSnapshot current, CancellationToken cancellationToken)
    {
        var archive = await Task.Run(() => ReadArchive(preview.ArchivePath, cancellationToken), cancellationToken);
        if (archive.Digest != preview.Digest) throw new InvalidDataException("备份文件在预览后发生变化，请重新选择。");
        var merged = BackupCatalogMerge.Merge(current, new(archive.Manifest.Catalog, archive.Manifest.Customizations));
        var existing = current.Catalog.Items.Select(i => i.Id).ToHashSet(StringComparer.Ordinal);
        var links = archive.Manifest.Links.ToDictionary(l => l.ItemId, StringComparer.Ordinal);
        var customIcons = (archive.Manifest.CustomIcons ?? []).ToDictionary(i => i.ItemId, StringComparer.Ordinal);
        var operation = Path.Combine(Path.GetFullPath(dataRoot), "shortcuts", "backup-" + Guid.NewGuid().ToString("N"));
        var owned = new List<string>(); var converted = new List<LauncherItem>(); var committed = false;
        operation = ResolveOwnedPath(dataRoot, operation); Directory.CreateDirectory(operation); operation = ResolveOwnedPath(dataRoot, operation);
        try
        {
            foreach (var item in merged.Snapshot.Catalog.Items)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (!existing.Contains(item.Id) && RegisteredApplicationIdentity.TryGetAppId(item.Target, out _))
                {
                    converted.Add(item with { SourceId = "manual" });
                    continue;
                }
                if (existing.Contains(item.Id) || !links.TryGetValue(item.Id, out var link)) { converted.Add(item); continue; }
                var name = Path.GetFileName(link.LinkEntry); var destination = ResolveOwnedPath(dataRoot, Path.Combine(operation, name));
                var source = ResolveOwnedPath(dataRoot, Path.Combine(operation, ".source-" + name));
                await WriteOwnedPayloadAsync(source, archive.Payloads[link.LinkEntry], owned, cancellationToken);
                owned.Add(destination);
                if (link.IconEntry is { } iconEntry)
                {
                    var iconDirectory = ResolveOwnedPath(dataRoot, Path.Combine(Path.GetFullPath(dataRoot), "shortcuts", "icons")); Directory.CreateDirectory(iconDirectory);
                    var icon = ResolveOwnedPath(dataRoot, Path.Combine(iconDirectory, Path.GetFileName(operation) + "-" + Path.GetFileName(iconEntry)));
                    await WriteOwnedPayloadAsync(icon, archive.Payloads[iconEntry], owned, cancellationToken);
                    await worker.RunAsync(() => { WindowsShortcutInspector.RewriteIcon(source, destination, icon); return true; }, cancellationToken);
                }
                else File.Copy(source, destination);
                File.Delete(source);
                converted.Add(item with { Target = new(LaunchTargetKind.Shortcut, destination), SourceId = "manual" });
            }
            var customizations = new List<UserCustomization>();
            foreach (var row in merged.Snapshot.Customizations)
            {
                if (current.Customizations.Any(c => c.ItemId == row.ItemId) || existing.Contains(row.ItemId)) { customizations.Add(row); continue; }
                var rebased = row with { CustomIconPath = null };
                if (customIcons.TryGetValue(row.ItemId, out var custom))
                {
                    var relative = "shortcuts/icons/custom/" + Path.GetFileName(operation) + "-" + Path.GetFileName(custom.IconEntry);
                    var iconPath = WindowsCustomIconStore.ResolveManagedPath(dataRoot, relative);
                    Directory.CreateDirectory(Path.GetDirectoryName(iconPath)!);
                    iconPath = WindowsCustomIconStore.ResolveManagedPath(dataRoot, relative);
                    var png = WindowsCustomIconStore.NormalizePng(archive.Payloads[custom.IconEntry]);
                    await WriteOwnedPayloadAsync(iconPath, png, owned, cancellationToken); rebased = row with { CustomIconPath = relative };
                }
                customizations.Add(rebased);
            }
            var result = merged with { Snapshot = merged.Snapshot with { Catalog = merged.Snapshot.Catalog with { Items = converted }, Customizations = customizations },
                Warnings = [.. archive.Manifest.Warnings, .. merged.Warnings] };
            cancellationToken.ThrowIfCancellationRequested();
            await store.SaveSnapshotAsync(result.Snapshot.Catalog, result.Snapshot.Customizations, cancellationToken);
            committed = true; return result;
        }
        finally { if (!committed) Cleanup(owned, operation, Path.Combine(Path.GetFullPath(dataRoot), "shortcuts")); else if (owned.Count == 0) Cleanup([], operation); }
    }

    private static (string Digest, BackupManifest Manifest, Dictionary<string, byte[]> Payloads) ReadArchive(string path, CancellationToken token)
    {
        byte[] bytes;
        using (var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            if (file.Length > MaximumArchiveBytes) throw new InvalidDataException("备份文件超过 256 MiB。");
            bytes = new byte[checked((int)file.Length)]; file.ReadExactly(bytes);
            if (file.ReadByte() != -1) throw new InvalidDataException("备份文件在读取时发生变化。");
        }
        token.ThrowIfCancellationRequested();
        using var zip = new ZipArchive(new MemoryStream(bytes), ZipArchiveMode.Read);
        if (zip.Entries.Count > 20000) throw new InvalidDataException("备份条目过多。");
        var payloads = new Dictionary<string, byte[]>(StringComparer.Ordinal); long expanded = 0;
        foreach (var entry in zip.Entries)
        {
            token.ThrowIfCancellationRequested();
            if (!EntryName.IsMatch(entry.FullName) || payloads.ContainsKey(entry.FullName) || entry.Length > (entry.FullName == "manifest.json" ? 16 : 8) * 1024L * 1024 ||
                (expanded += entry.Length) > MaximumArchiveBytes) throw new InvalidDataException("备份包含无效路径、重复条目或过大的数据。");
            using var stream = entry.Open(); var data = new byte[checked((int)entry.Length)]; stream.ReadExactly(data);
            if (stream.ReadByte() != -1) throw new InvalidDataException("备份条目长度不匹配。");
            payloads.Add(entry.FullName, data);
        }
        if (!payloads.TryGetValue("manifest.json", out var manifestBytes)) throw new InvalidDataException("缺少备份清单。");
        var manifest = JsonSerializer.Deserialize<BackupManifest>(manifestBytes, JsonOptions) ?? throw new InvalidDataException("备份清单为空。");
        if (manifest.Version != 1 || manifest.Links is null || manifest.Warnings is null) throw new InvalidDataException("备份版本不支持或清单不完整。");
        BackupCatalogMerge.Validate(new(manifest.Catalog, manifest.Customizations));
        if (manifest.Links.Any(l => l is null || !manifest.Catalog.Items.Any(i => i.Id == l.ItemId) || l.LinkEntry is null || !l.LinkEntry.StartsWith("links/", StringComparison.Ordinal) ||
            !payloads.ContainsKey(l.LinkEntry) || l.IconEntry is { } icon && (!icon.StartsWith("icons/", StringComparison.Ordinal) || !payloads.ContainsKey(icon))) ||
            manifest.Links.Select(l => l.ItemId).Distinct().Count() != manifest.Links.Count ||
            manifest.Links.Select(l => l.LinkEntry).Distinct().Count() != manifest.Links.Count) throw new InvalidDataException("备份链接清单无效。");
        var customIcons = manifest.CustomIcons ?? [];
        if (customIcons.Any(i => i is null || !manifest.Catalog.Items.Any(item => item.Id == i.ItemId) ||
                i.IconEntry is null || !i.IconEntry.StartsWith("custom-icons/", StringComparison.Ordinal) || !payloads.ContainsKey(i.IconEntry) ||
                !manifest.Customizations.Any(row => row.ItemId == i.ItemId && row.CustomIconPath == i.IconEntry)) ||
            customIcons.Select(i => i.ItemId).Distinct().Count() != customIcons.Count || customIcons.Select(i => i.IconEntry).Distinct().Count() != customIcons.Count)
            throw new InvalidDataException("备份自定义图标清单无效。");
        foreach (var icon in customIcons) { token.ThrowIfCancellationRequested(); _ = WindowsCustomIconStore.NormalizePng(payloads[icon.IconEntry]); }
        return (Convert.ToHexString(SHA256.HashData(bytes)), manifest, payloads);
    }

    private static byte[] MakeIco(byte[] png)
    {
        if (png.Length < 24) throw new InvalidDataException("图标数据不完整。");
        var width = System.Buffers.Binary.BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(16, 4));
        var height = System.Buffers.Binary.BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(20, 4));
        if (width is < 1 or > 256 || height is < 1 or > 256) throw new InvalidDataException("图标尺寸无效。");
        using var memory = new MemoryStream(); using var writer = new BinaryWriter(memory);
        writer.Write((ushort)0); writer.Write((ushort)1); writer.Write((ushort)1); writer.Write(width == 256 ? (byte)0 : (byte)width); writer.Write(height == 256 ? (byte)0 : (byte)height);
        writer.Write((ushort)0); writer.Write((ushort)1); writer.Write((ushort)32); writer.Write(png.Length); writer.Write(22); writer.Write(png); return memory.ToArray();
    }

    private async Task WriteOwnedPayloadAsync(string path, byte[] payload, List<string> owned, CancellationToken token)
    {
        path = ResolveOwnedPath(dataRoot, path);
        await using var file = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None, 4096, useAsync: true);
        owned.Add(path);
        await file.WriteAsync(payload, token);
    }

    private static string ResolveOwnedPath(string root, string path)
    {
        var absoluteRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
        var candidate = Path.GetFullPath(path);
        var prefix = Path.EndsInDirectorySeparator(absoluteRoot) ? absoluteRoot : absoluteRoot + Path.DirectorySeparatorChar;
        if (!candidate.Equals(absoluteRoot, StringComparison.OrdinalIgnoreCase) && !candidate.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("备份写入路径越界。");
        static void CheckDirectoryLink(string value)
        {
            try { if ((File.GetAttributes(value) & FileAttributes.ReparsePoint) != 0) throw new InvalidDataException("备份目录不能包含目录链接。"); }
            catch (FileNotFoundException) { }
            catch (DirectoryNotFoundException) { }
        }
        CheckDirectoryLink(absoluteRoot);
        var current = absoluteRoot;
        foreach (var part in Path.GetRelativePath(absoluteRoot, candidate).Split(Path.DirectorySeparatorChar))
        { current = Path.Combine(current, part); CheckDirectoryLink(current); }
        return candidate;
    }

    private static void Cleanup(IReadOnlyList<string> files, string operation, string? allowedRoot = null)
    {
        var root = Path.GetFullPath(allowedRoot ?? operation).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        foreach (var path in files.Distinct())
        {
            if (!Path.GetFullPath(path).StartsWith(root, StringComparison.OrdinalIgnoreCase)) throw new InvalidOperationException("备份清理路径越界。");
            try { File.Delete(ResolveOwnedPath(allowedRoot ?? operation, path)); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
        try { Directory.Delete(ResolveOwnedPath(allowedRoot ?? operation, operation)); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }
}

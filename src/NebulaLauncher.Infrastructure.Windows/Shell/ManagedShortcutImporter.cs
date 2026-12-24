using System.Security.Cryptography;
using System.Text;
using NebulaLauncher.Application.Catalog;
using NebulaLauncher.Application.Contracts;
using NebulaLauncher.Core.Models;

namespace NebulaLauncher.Infrastructure.Windows.Shell;

public sealed class ManagedShortcutImporter(ShellStaWorker worker, WindowsApplicationIconProvider icons, string directory) : IShortcutImporter
{
    private readonly string _directory = Path.GetFullPath(directory);

    public bool IsManaged(LaunchTarget target)
    {
        if (target.Kind != LaunchTargetKind.Shortcut || !Path.IsPathFullyQualified(target.Value)) return false;
        try { return !string.Equals(ResolveManagedPath(target.Value), Path.TrimEndingDirectorySeparator(_directory), StringComparison.OrdinalIgnoreCase); }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException or NotSupportedException) { return false; }
    }

    public Task<ShortcutImportResult> ImportAsync(string path, CancellationToken cancellationToken = default) =>
        worker.RunAsync(() => Import(path), cancellationToken);

    private ShortcutImportResult Import(string path)
    {
        var source = Path.GetFullPath(path);
        if (!File.Exists(source)) throw new FileNotFoundException("导入的文件不存在。", source);
        var metadata = ResolveTarget(source);
        var identity = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(source.ToUpperInvariant())));
        var name = Path.GetFileNameWithoutExtension(source);
        if (string.IsNullOrWhiteSpace(name)) name = Path.GetFileName(source);
        var safeName = string.Concat(name.Where(c => !Path.GetInvalidFileNameChars().Contains(c))).TrimEnd(' ', '.');
        if (safeName.Length > 36) safeName = safeName[..36];
        var protocol = Uri.TryCreate(metadata.TargetPath, UriKind.Absolute, out var uri) && !uri.IsFile;
        var extension = protocol ? ".url" : ".lnk";
        Directory.CreateDirectory(ResolveManagedPath(_directory));
        var destination = ResolveManagedPath(Path.Combine(_directory, safeName + "-" + identity[..32] + extension));
        var iconDirectory = ResolveManagedPath(Path.Combine(_directory, "icons"));
        var png = icons.ReadOnShellThread(new(LaunchTargetKind.Shortcut, source), metadata);
        if (png is not null)
        {
            Directory.CreateDirectory(iconDirectory);
            var iconPath = ResolveManagedPath(Path.Combine(iconDirectory, identity + ".ico"));
            AtomicWrite(iconPath, temporary =>
            {
                using var writer = new BinaryWriter(File.Create(temporary));
                writer.Write((ushort)0); writer.Write((ushort)1); writer.Write((ushort)1);
                var width = System.Buffers.Binary.BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(16, 4));
                var height = System.Buffers.Binary.BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(20, 4));
                writer.Write(width == 256 ? (byte)0 : checked((byte)width));
                writer.Write(height == 256 ? (byte)0 : checked((byte)height));
                writer.Write((byte)0); writer.Write((byte)0);
                writer.Write((ushort)1); writer.Write((ushort)32); writer.Write(png.Length); writer.Write(22); writer.Write(png);
            });
            metadata = metadata with { IconPath = iconPath, IconIndex = 0 };
        }
        AtomicWrite(destination, temporary =>
        {
            if (protocol)
            {
                if (metadata.TargetPath.Contains('\r') || metadata.TargetPath.Contains('\n')) throw new InvalidDataException("协议目标格式无效。");
                File.WriteAllText(temporary, $"[InternetShortcut]\r\nURL={metadata.TargetPath}\r\nIconFile={metadata.IconPath}\r\nIconIndex={metadata.IconIndex}\r\n", Encoding.Unicode);
            }
            else WindowsShortcutInspector.CreateLink(temporary, metadata,
                Path.GetExtension(source).Equals(".lnk", StringComparison.OrdinalIgnoreCase) ? source : null);
        });
        var item = new LauncherItem(identity, name, "manual", "manual", new(LaunchTargetKind.Shortcut, destination));
        _ = icons.ReadOnShellThread(item.Target);
        return new(item, png is not null);
    }

    internal static ShortcutMetadata ResolveTarget(string source)
    {
        var current = source;
        var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        ShortcutMetadata? outer = null;
        for (var depth = 0; depth < 16; depth++)
        {
            if (!visited.Add(current)) throw new InvalidDataException("快捷方式循环引用，无法找到目标。");
            var isLink = Path.GetExtension(current).ToLowerInvariant() is ".lnk" or ".url";
            if (!isLink)
            {
                if (!File.Exists(current) && !Directory.Exists(current)) throw new FileNotFoundException("快捷方式目标不存在。", current);
                return (outer ?? new()) with { TargetPath = current,
                    WorkingDirectory = !string.IsNullOrEmpty(outer?.WorkingDirectory) ? outer.WorkingDirectory : Path.GetDirectoryName(current) ?? "" };
            }
            var metadata = WindowsShortcutInspector.Read(current);
            if (string.IsNullOrWhiteSpace(metadata.TargetPath))
                throw new InvalidDataException("无法解析此快捷方式的目标；可直接导入目标程序或文件。");
            outer = outer is null ? metadata : metadata with
            {
                Arguments = string.IsNullOrEmpty(outer.Arguments) ? metadata.Arguments : outer.Arguments,
                WorkingDirectory = string.IsNullOrEmpty(outer.WorkingDirectory) ? metadata.WorkingDirectory : outer.WorkingDirectory,
                IconPath = string.IsNullOrEmpty(outer.IconPath) ? metadata.IconPath : outer.IconPath,
                IconIndex = string.IsNullOrEmpty(outer.IconPath) ? metadata.IconIndex : outer.IconIndex
            };
            if (Uri.TryCreate(metadata.TargetPath, UriKind.Absolute, out var uri) && !uri.IsFile) return outer;
            current = uri is { IsFile: true } ? uri.LocalPath : Path.GetFullPath(metadata.TargetPath, Path.GetDirectoryName(current)!);
        }
        throw new InvalidDataException("快捷方式引用层数过多，无法确定目标。");
    }

    private string ResolveManagedPath(string path)
    {
        var root = Path.TrimEndingDirectorySeparator(_directory);
        var candidate = Path.GetFullPath(path);
        var prefix = Path.EndsInDirectorySeparator(root) ? root : root + Path.DirectorySeparatorChar;
        if (!string.Equals(candidate, root, StringComparison.OrdinalIgnoreCase) && !candidate.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("托管快捷方式路径必须位于存储目录内。");
        static void Check(string value)
        {
            try { if ((File.GetAttributes(value) & FileAttributes.ReparsePoint) != 0) throw new InvalidDataException("托管快捷方式路径不能包含目录或文件链接。"); }
            catch (FileNotFoundException) { }
            catch (DirectoryNotFoundException) { }
        }
        if (Path.GetDirectoryName(root) is { } dataRoot) Check(dataRoot);
        Check(root);
        var current = root;
        var relative = Path.GetRelativePath(root, candidate);
        if (relative != ".")
            foreach (var part in relative.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar))
            { current = Path.Combine(current, part); Check(current); }
        return candidate;
    }

    private void AtomicWrite(string destination, Action<string> write)
    {
        destination = ResolveManagedPath(destination);
        var temporary = ResolveManagedPath(Path.Combine(Path.GetDirectoryName(destination)!, "." + Guid.NewGuid().ToString("N") + Path.GetExtension(destination)));
        try { write(temporary); File.Move(ResolveManagedPath(temporary), ResolveManagedPath(destination), true); }
        finally
        {
            // If a directory was replaced by a link during the operation, do not
            // clean through it and risk deleting a file outside the owned directory.
            try { if (File.Exists(ResolveManagedPath(temporary))) File.Delete(temporary); }
            catch (IOException) { }
            catch (InvalidDataException) { }
            catch (UnauthorizedAccessException) { }
        }
    }
}

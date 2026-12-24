using System.Text.RegularExpressions;

namespace NebulaLauncher.Infrastructure.Windows.Maintenance;

public sealed record OwnedCleanupFile(string RelativePath, long Length, DateTime LastWriteTimeUtc);
public sealed record OwnedCleanupRoot(OwnedDataRoot Ownership, IReadOnlyList<OwnedCleanupFile> Files, IReadOnlyList<string> Directories, bool Shared, bool CanClean = true);
public sealed record OwnedDataCleanupPlan(string ExecutablePath, string OwnerSid, bool KeepUserData,
    IReadOnlyList<OwnedCleanupRoot> Roots, IReadOnlyList<string> Warnings);
public sealed record MaintenanceCleanupProof(bool IsOriginalUserNonElevated, bool ProcessesExited, bool UninstallSucceeded, string? OwnerSid = null);
public sealed record OwnedDataCleanupResult(IReadOnlyList<string> DeletedFiles, IReadOnlyList<string> PreservedDataRoots, IReadOnlyList<string> Warnings);

/// <summary>Deletes only generated data names in registered, current-user data roots after confirmed exit and successful uninstall.</summary>
public sealed class OwnedDataCleanup(InstallationOwnershipStore ownership)
{
    private static readonly Regex Hash = Pattern(@"\A[0-9a-f]{64}\z");
    private static readonly Regex GuidName = Pattern(@"\A[0-9a-f]{32}\z");
    private static readonly Regex ImportedLink = Pattern(@"\A[^<>:""/\\|?*\x00-\x1f]{0,36}-[0-9a-f]{32}\.(lnk|url)\z");
    private static readonly Regex TemporaryImport = Pattern(@"\A\.[0-9a-f]{32}\.(lnk|url|ico)\z");
    private static readonly Regex BackupIcon = Pattern(@"\Abackup-[0-9a-f]{32}-[0-9a-f]{64}\.(ico|png)\z");
    private static readonly Regex LockLog = Pattern(@"\Ascreen-lock-v1-\d{8}T\d{9}Z-\d+-[0-9a-f]{32}-0[1-4]\.jsonl\z");
    private static readonly Regex StagedLink = Pattern(@"\A(\.source-)?[0-9a-f]{64}\.(lnk|url)\z");

    public OwnedDataCleanupPlan CreatePlan(string executablePath, bool keepUserData)
    {
        var executable = InstallationOwnershipStore.NormalizeExecutable(executablePath);
        var resolved = ownership.GetOwnedDataRoots(executable); var warnings = resolved.Warnings.ToList();
        var roots = new List<OwnedCleanupRoot>();
        foreach (var root in resolved.Roots)
        {
            var files = new List<OwnedCleanupFile>(); var directories = new List<string>();
            var initialWarningCount = warnings.Count;
            var shared = root.Receipt.Owners.Any(owner => !string.Equals(owner, executable, StringComparison.OrdinalIgnoreCase));
            if (!keepUserData && !shared)
            {
                try
                {
                    using var paths = OwnedDataPathLease.Open(root.DataRoot);
                    Collect(root.DataRoot, paths, files, directories, warnings);
                }
                catch (Exception exception) when (InstallationOwnershipStore.IsStorageFailure(exception))
                { warnings.Add("数据目录暂不能安全预览，保留：" + exception.Message); }
            }
            if (shared) warnings.Add("数据目录同时供其他安装或便携版本使用；仅解除本安装关联，保留共享数据。");
            roots.Add(new(root, files, directories, shared, keepUserData || shared || warnings.Count == initialWarningCount));
        }
        return new(executable, ownership.User.OwnerSid, keepUserData, roots, warnings);
    }

    public OwnedDataCleanupResult Execute(OwnedDataCleanupPlan plan, MaintenanceCleanupProof proof)
    {
        ownership.RequireOrdinaryUser();
        if (!proof.IsOriginalUserNonElevated || !proof.ProcessesExited || !proof.UninstallSucceeded ||
            plan.OwnerSid != ownership.User.OwnerSid || proof.OwnerSid is not null && proof.OwnerSid != ownership.User.OwnerSid)
            throw new InvalidOperationException("尚未确认原用户、正常退出或卸载成功；用户数据及入口保持不变。");
        var executable = InstallationOwnershipStore.NormalizeExecutable(plan.ExecutablePath);
        var verified = ownership.GetOwnedDataRoots(executable);
        var registered = verified.Roots.ToDictionary(root => root.DataRoot, StringComparer.OrdinalIgnoreCase);
        var warnings = plan.Warnings.Concat(verified.Warnings).Distinct().ToList();
        var deleted = new List<string>(); var preserved = new List<string>(); var failures = new List<string>();
        foreach (var entry in plan.Roots)
        {
            var root = entry.Ownership.DataRoot;
            try
            {
                if (!registered.TryGetValue(root, out var current) || current.ReceiptDigest != entry.Ownership.ReceiptDigest)
                    throw new InvalidOperationException("数据归属在预览后改变，保留该目录。");
                using var mutex = ownership.AcquireRootMutex(root);
                using var paths = OwnedDataPathLease.Open(root);
                current = ownership.ReadReceipt(root) ?? throw new InvalidDataException("数据归属收据已消失，保留目录。");
                ownership.ValidateReceipt(current.Receipt, root);
                if (current.ReceiptDigest != entry.Ownership.ReceiptDigest ||
                    !current.Receipt.Owners.Contains(executable, StringComparer.OrdinalIgnoreCase))
                    throw new InvalidOperationException("数据归属在预览后改变，保留该目录。");
                var remainingOwners = current.Receipt.Owners.Where(owner => !string.Equals(owner, executable, StringComparison.OrdinalIgnoreCase)).ToArray();
                if (plan.KeepUserData || remainingOwners.Length != 0)
                {
                    preserved.Add(root);
                    Detach(root, current, remainingOwners);
                    continue;
                }
                if (!entry.CanClean) throw new InvalidOperationException("该目录在预览时无法完整安全检查，保留数据及归属登记。");

                // Rebuild the generated-name set; a fabricated plan cannot turn arbitrary filenames into owned files.
                var nowFiles = new List<OwnedCleanupFile>(); var nowDirectories = new List<string>();
                var initialWarningCount = warnings.Count;
                Collect(root, paths, nowFiles, nowDirectories, warnings);
                if (warnings.Count != initialWarningCount) throw new InvalidOperationException("清理前目录不能完整安全检查，保留数据及归属登记。");
                var known = nowFiles.ToDictionary(file => file.RelativePath, StringComparer.OrdinalIgnoreCase);
                var allRemoved = true;
                foreach (var file in entry.Files)
                {
                    try
                    {
                        if (!IsOwnedRelativePath(file.RelativePath)) throw new InvalidDataException("清理计划含非自有文件，已保留。");
                        if (!known.TryGetValue(file.RelativePath, out var fresh)) continue;
                        if (fresh.Length != file.Length || fresh.LastWriteTimeUtc != file.LastWriteTimeUtc)
                            throw new InvalidOperationException("自有文件在预览后改变，保留该文件。");
                        var path = Path.Combine(root, file.RelativePath.Replace('/', Path.DirectorySeparatorChar));
                        paths.HoldDirectory(Path.GetDirectoryName(path)!);
                        OwnedDataPathLease.DeleteVerifiedFile(path, fresh.Length, fresh.LastWriteTimeUtc); deleted.Add(path);
                    }
                    catch (Exception exception) when (InstallationOwnershipStore.IsStorageFailure(exception))
                    { allRemoved = false; warnings.Add("未清理文件：" + exception.Message); }
                }
                if (nowFiles.Any(file => !entry.Files.Any(old => old.RelativePath.Equals(file.RelativePath, StringComparison.OrdinalIgnoreCase))))
                { allRemoved = false; warnings.Add("预览后出现新的自有文件，已保留新文件及归属登记。"); }
                if (!allRemoved) { preserved.Add(root); failures.Add(root); continue; }
                Detach(root, current, []);
                foreach (var directory in nowDirectories.OrderByDescending(path => path.Count(c => c == '/')))
                {
                    var full = Path.Combine(root, directory.Replace('/', Path.DirectorySeparatorChar));
                    try
                    {
                        if (!Directory.Exists(full) || Directory.EnumerateFileSystemEntries(full).Any()) continue;
                        paths.ReleaseDirectory(full);
                        if ((File.GetAttributes(full) & FileAttributes.ReparsePoint) != 0) continue;
                        Directory.Delete(full, recursive: false);
                    }
                    catch (Exception exception) when (InstallationOwnershipStore.IsStorageFailure(exception))
                    { warnings.Add("空数据子目录未移除：" + exception.Message); }
                }
                if (Directory.EnumerateFileSystemEntries(root).Any())
                { preserved.Add(root); warnings.Add("数据根内有非自有文件，已保留这些文件和目录。"); }
                // Never recursively remove the root, even when it happens to be empty.
            }
            catch (Exception exception) when (InstallationOwnershipStore.IsStorageFailure(exception))
            { preserved.Add(root); failures.Add(root); warnings.Add("保留数据目录：" + exception.Message); }
        }
        // Retain roots that were not in this preview or could not be cleaned, so failures do not lose their association.
        var retained = registered.Keys.Where(root => failures.Contains(root, StringComparer.OrdinalIgnoreCase) ||
            !plan.Roots.Any(entry => entry.Ownership.DataRoot.Equals(root, StringComparison.OrdinalIgnoreCase))).ToArray();
        try { ownership.UpdateRegistryUsage(executable, retained); }
        catch (Exception exception) when (InstallationOwnershipStore.IsStorageFailure(exception)) { warnings.Add("数据登记未更新：" + exception.Message); }
        return new(deleted, preserved.Distinct(StringComparer.OrdinalIgnoreCase).ToArray(), warnings.Distinct().ToArray());
    }

    private void Detach(string root, OwnedDataRoot current, IReadOnlyList<string> remainingOwners)
    {
        if (remainingOwners.Count != 0) ownership.WriteReceipt(root, current.Receipt with { Owners = remainingOwners }, current.ReceiptDigest);
        else
        {
            if (ownership.ReadReceipt(root)?.ReceiptDigest != current.ReceiptDigest) throw new InvalidOperationException("数据收据已改变，保留登记。");
            OwnedDataPathLease.DeleteVerifiedReceipt(Path.Combine(root, InstallationOwnershipStore.ReceiptFileName), current.ReceiptDigest);
        }
    }

    private static void Collect(string root, OwnedDataPathLease paths, List<OwnedCleanupFile> files, List<string> directories, List<string> warnings)
    {
        foreach (var name in new[] { "launcher.db", "launcher.db-journal", "launcher.db-wal", "launcher.db-shm" }) AddFile(name);
        foreach (var container in new[] { "icons", "logs", "shortcuts", "shortcuts/icons", "shortcuts/icons/custom", "launches", "wallpapers", "wallpapers/custom" }) Scan(container);
        foreach (var container in new[] { "shortcuts", "backup-staging" })
        {
            var directory = Path.Combine(root, container);
            if (!Directory.Exists(directory)) continue;
            try
            {
                paths.HoldDirectory(directory);
                if (!directories.Contains(container)) directories.Add(container);
                foreach (var child in Directory.EnumerateDirectories(directory, "*", SearchOption.TopDirectoryOnly))
                {
                    var name = Path.GetFileName(child);
                    if (container == "shortcuts" ? name.StartsWith("backup-", StringComparison.OrdinalIgnoreCase) && GuidName.IsMatch(name[7..]) : GuidName.IsMatch(name))
                        Scan(container + "/" + name);
                }
            }
            catch (Exception exception) when (InstallationOwnershipStore.IsStorageFailure(exception)) { warnings.Add("数据子目录已保留：" + exception.Message); }
        }
        void Scan(string relative)
        {
            var directory = Path.Combine(root, relative.Replace('/', Path.DirectorySeparatorChar));
            if (!Directory.Exists(directory)) return;
            try
            {
                paths.HoldDirectory(directory); if (!directories.Contains(relative)) directories.Add(relative);
                foreach (var file in Directory.EnumerateFiles(directory, "*", SearchOption.TopDirectoryOnly)) AddFile(relative + "/" + Path.GetFileName(file));
            }
            catch (Exception exception) when (InstallationOwnershipStore.IsStorageFailure(exception)) { warnings.Add("数据子目录已保留：" + exception.Message); }
        }
        void AddFile(string relative)
        {
            if (!IsOwnedRelativePath(relative)) return;
            var path = Path.Combine(root, relative.Replace('/', Path.DirectorySeparatorChar));
            if (!File.Exists(path)) return;
            try
            {
                var info = new FileInfo(path);
                if ((info.Attributes & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0) throw new InvalidDataException("自有文件是链接，保留。");
                files.Add(new(relative, info.Length, info.LastWriteTimeUtc));
            }
            catch (Exception exception) when (InstallationOwnershipStore.IsStorageFailure(exception)) { warnings.Add("数据文件已保留：" + exception.Message); }
        }
    }

    internal static bool IsOwnedRelativePath(string path)
    {
        if (path.Contains('\\') || path.StartsWith('/') || path.Split('/').Any(part => part is "." or ".." or "")) return false;
        var parts = path.Split('/'); var name = parts[^1];
        if (parts.Length == 1) return name is "launcher.db" or "launcher.db-journal" or "launcher.db-wal" or "launcher.db-shm";
        if (parts.Length == 2)
            return parts[0] switch
            {
                "icons" => name.EndsWith(".png", StringComparison.OrdinalIgnoreCase) && Hash.IsMatch(name[..^4]),
                "logs" => LockLog.IsMatch(name),
                "launches" => name.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase) && GuidName.IsMatch(name[..^4]),
                "shortcuts" => ImportedLink.IsMatch(name) || TemporaryImport.IsMatch(name),
                _ => false
            };
        if (parts.Length == 3 && parts[0] == "shortcuts" && parts[1] == "icons")
            return name.EndsWith(".ico", StringComparison.OrdinalIgnoreCase) && (Hash.IsMatch(name[..^4]) || BackupIcon.IsMatch(name)) || TemporaryImport.IsMatch(name);
        if (parts.Length == 4 && parts[0] == "shortcuts" && parts[1] == "icons" && parts[2] == "custom")
            return name.EndsWith(".png", StringComparison.OrdinalIgnoreCase) && (GuidName.IsMatch(name[..^4]) || BackupIcon.IsMatch(name));
        if (parts.Length == 3 && parts[0] == "wallpapers" && parts[1] == "custom")
            return name.EndsWith(".png", StringComparison.OrdinalIgnoreCase) && GuidName.IsMatch(name[..^4]);
        if (parts.Length == 3 && parts[0] == "shortcuts" && parts[1].StartsWith("backup-", StringComparison.OrdinalIgnoreCase) && GuidName.IsMatch(parts[1][7..]))
            return StagedLink.IsMatch(name);
        if (parts.Length == 3 && parts[0] == "backup-staging" && GuidName.IsMatch(parts[1])) return StagedLink.IsMatch(name);
        return false;
    }
    private static Regex Pattern(string expression) => new(expression, RegexOptions.CultureInvariant | RegexOptions.IgnoreCase | RegexOptions.NonBacktracking);
}

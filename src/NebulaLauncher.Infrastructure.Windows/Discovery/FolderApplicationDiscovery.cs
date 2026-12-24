using System.Security.Cryptography;
using System.Text;
using NebulaLauncher.Application.Contracts;
using NebulaLauncher.Application.Catalog;
using NebulaLauncher.Core.Models;
using NebulaLauncher.Infrastructure.Windows.Shell;

namespace NebulaLauncher.Infrastructure.Windows.Discovery;

public sealed class FolderApplicationDiscovery(ShellStaWorker? worker = null, WindowsApplicationIconProvider? icons = null,
    string? excludedDataRoot = null) : IApplicationDiscovery
{
    private readonly string? _excludedDataRoot = excludedDataRoot is null ? null : WindowsSourcePaths.Canonicalize(excludedDataRoot);
    public async Task<DiscoveryResult> DiscoverAsync(
        IReadOnlyList<ApplicationSource> sources, CancellationToken cancellationToken = default)
    {
        if (worker is not null) return await worker.RunAsync(() => Scan(sources, cancellationToken), cancellationToken);
        using var localWorker = new ShellStaWorker();
        return await localWorker.RunAsync(() => Scan(sources, cancellationToken), cancellationToken);
    }

    private DiscoveryResult Scan(IReadOnlyList<ApplicationSource> sources, CancellationToken cancellationToken)
    {
        var items = new Dictionary<string, LauncherItem>(StringComparer.Ordinal);
        var warnings = new List<string>();
        var exclusions = new Dictionary<string, DiscoveryExclusion>(StringComparer.Ordinal);
        foreach (var source in sources)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!Directory.Exists(source.DirectoryPath))
            {
                warnings.Add($"来源暂不可用：{source.Name}");
                continue;
            }
            try
            {
                var sourcePath = WindowsSourcePaths.Canonicalize(source.DirectoryPath);
                if (_excludedDataRoot is not null && WindowsSourcePaths.Contains(_excludedDataRoot, sourcePath))
                    throw new IOException("该来源属于启动器自己的数据目录，已停止扫描。");
                if (WindowsSourcePaths.HasReparseAncestor(sourcePath))
                    throw new IOException("该来源是目录链接或重解析点，已停止扫描。");
                foreach (var file in EnumerateFiles(sourcePath, cancellationToken))
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (!IsSupported(file)) continue;
                    var item = FromFile(file, source.CategoryId, source.Id);
                    var metadata = WindowsShortcutInspector.Read(file);
                    var reason = ShortcutInclusionPolicy.ExclusionReason(item.Name, metadata);
                    if (reason is not null)
                    {
                        exclusions.TryAdd(item.Id, new(item.Id, item.Name, reason));
                        continue;
                    }
                    if (source.CategoryId == FunctionalCategories.Other)
                        item = item with { CategoryId = ApplicationCategoryClassifier.Classify(item.Name, metadata,
                            Path.GetRelativePath(source.DirectoryPath, file)) };
                    items.TryAdd(item.Id, item);
                    _ = icons?.ReadOnShellThread(item.Target, metadata);
                }
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentException)
            {
                warnings.Add($"无法完整读取 {source.Name}：{exception.Message}");
            }
        }
        return new DiscoveryResult(items.Values.OrderBy(x => x.Name, StringComparer.CurrentCultureIgnoreCase).ToArray(), warnings,
            exclusions.Values.ToArray());
    }

    private IEnumerable<string> EnumerateFiles(string root, CancellationToken cancellationToken)
    {
        var directories = new Stack<string>();
        directories.Push(root);
        var options = new EnumerationOptions
        {
            RecurseSubdirectories = false,
            IgnoreInaccessible = false,
            AttributesToSkip = FileAttributes.ReparsePoint | FileAttributes.System
        };
        while (directories.TryPop(out var directory))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (_excludedDataRoot is not null && WindowsSourcePaths.Contains(_excludedDataRoot, directory)) continue;
            // Recheck at traversal time: a directory can become a link after it was enumerated.
            if (WindowsSourcePaths.HasReparseAncestor(directory)) throw new IOException("扫描目录在读取时变为目录链接。");
            foreach (var file in Directory.EnumerateFiles(directory, "*", options))
            {
                cancellationToken.ThrowIfCancellationRequested();
                yield return file;
            }
            foreach (var child in Directory.EnumerateDirectories(directory, "*", options)) directories.Push(child);
        }
    }

    public static bool IsSupported(string path) => Path.GetExtension(path).ToLowerInvariant() is ".lnk" or ".url" or ".exe";

    public static LauncherItem FromFile(string path, string categoryId, string sourceId)
    {
        if (!IsSupported(path)) throw new ArgumentException("仅支持 .lnk、.url 和 .exe 文件。", nameof(path));
        var fullPath = Path.GetFullPath(path);
        // Shortcut identity is its source path: different shortcuts may carry different arguments.
        var identity = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(fullPath.ToUpperInvariant())));
        var kind = Path.GetExtension(fullPath).Equals(".exe", StringComparison.OrdinalIgnoreCase)
            ? LaunchTargetKind.Executable : LaunchTargetKind.Shortcut;
        var name = Path.GetFileNameWithoutExtension(fullPath);
        return new(identity, string.IsNullOrEmpty(name) ? Path.GetFileName(fullPath) : name, categoryId, sourceId, new(kind, fullPath));
    }
}

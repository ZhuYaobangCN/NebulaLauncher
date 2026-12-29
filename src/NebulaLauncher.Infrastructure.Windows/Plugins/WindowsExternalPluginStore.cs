using System.IO;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using NebulaLauncher.Application.Plugins;
using NebulaLauncher.Core.Plugins;

namespace NebulaLauncher.Infrastructure.Windows.Plugins;

public sealed class WindowsExternalPluginStore : IExternalPluginStore
{
    private const long MaximumManifestBytes = 64 * 1024;
    private const long MaximumScriptBytes = 256 * 1024;
    private const long MaximumPackageTotalBytes = 2 * 1024 * 1024;
    private const int MaximumPackageFiles = 64;
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true
    };

    public WindowsExternalPluginStore(string dataRoot)
    {
        if (string.IsNullOrWhiteSpace(dataRoot)) throw new ArgumentException("数据目录不能为空。", nameof(dataRoot));
        PluginsRootDirectory = Path.GetFullPath(Path.Combine(dataRoot, "plugins"));
    }

    public string PluginsRootDirectory { get; }

    public ExternalPluginDiscoveryResult Discover()
    {
        var plugins = new List<InstalledExternalPlugin>();
        var warnings = new List<string>();
        if (!Directory.Exists(PluginsRootDirectory)) return new(plugins, warnings);
        if (IsReparsePoint(PluginsRootDirectory))
        {
            warnings.Add("外部插件目录为符号链接，已跳过加载。");
            return new(plugins, warnings);
        }

        var seenIds = new HashSet<string>(StringComparer.Ordinal);
        foreach (var dir in Directory.GetDirectories(PluginsRootDirectory).OrderBy(x => x, StringComparer.OrdinalIgnoreCase))
        {
            var folderName = Path.GetFileName(dir);
            if (folderName.StartsWith(".staging-", StringComparison.OrdinalIgnoreCase)) continue;
            if (IsReparsePoint(dir))
            {
                warnings.Add($"跳过符号链接插件目录：{folderName}");
                continue;
            }
            try
            {
                var plugin = LoadValidatedPlugin(dir);
                if (!seenIds.Add(plugin.Manifest.Id))
                {
                    warnings.Add($"发现重复插件标识 {plugin.Manifest.Id}（目录 {folderName}），已忽略。");
                    continue;
                }
                plugins.Add(plugin);
            }
            catch (Exception exception) when (exception is IOException or InvalidDataException or JsonException or UnauthorizedAccessException or ArgumentException)
            {
                warnings.Add($"插件目录 {folderName} 未能加载：{exception.Message}");
            }
        }
        return new(plugins.OrderBy(p => p.Manifest.Name, StringComparer.CurrentCultureIgnoreCase).ToArray(), warnings);
    }

    public ExternalPluginImportPreview InspectPackage(string sourcePath)
    {
        var (manifest, _) = ReadManifestFromSource(sourcePath);
        var existingDir = Path.Combine(PluginsRootDirectory, manifest.Id);
        return new(manifest, manifest.Permissions.ComputeFingerprint(), Directory.Exists(existingDir));
    }

    public InstalledExternalPlugin ImportPackage(string sourcePath)
    {
        if (string.IsNullOrWhiteSpace(sourcePath)) throw new ArgumentException("请提供插件包或清单路径。");
        var fullSource = Path.GetFullPath(sourcePath.Trim());
        if (!File.Exists(fullSource) && !Directory.Exists(fullSource))
            throw new FileNotFoundException("找不到指定的插件文件或目录。", fullSource);

        Directory.CreateDirectory(PluginsRootDirectory);
        if (IsReparsePoint(PluginsRootDirectory))
            throw new IOException("外部插件根目录不能是符号链接。");

        var stagingDir = Path.Combine(PluginsRootDirectory, ".staging-" + Guid.NewGuid().ToString("N")[..10]);
        Directory.CreateDirectory(stagingDir);
        try
        {
            if (File.Exists(fullSource) && fullSource.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
            {
                ExtractValidatedZip(fullSource, stagingDir);
            }
            else
            {
                var sourceDir = File.Exists(fullSource)
                    ? (Path.GetFileName(fullSource).Equals("manifest.json", StringComparison.OrdinalIgnoreCase)
                        ? Path.GetDirectoryName(fullSource)!
                        : throw new InvalidDataException("仅支持导入 .zip 插件包或插件目录中的 manifest.json。"))
                    : fullSource;
                CopyValidatedDirectory(sourceDir, stagingDir);
            }

            var validated = LoadValidatedPlugin(stagingDir);
            var targetDir = Path.Combine(PluginsRootDirectory, validated.Manifest.Id);
            EnsureInsideRoot(PluginsRootDirectory, targetDir);
            if (Directory.Exists(targetDir))
            {
                if (IsReparsePoint(targetDir)) throw new IOException("目标插件路径是符号链接，拒绝覆盖。");
                Directory.Delete(targetDir, recursive: true);
            }
            Directory.Move(stagingDir, targetDir);
            return LoadValidatedPlugin(targetDir);
        }
        catch
        {
            try { if (Directory.Exists(stagingDir)) Directory.Delete(stagingDir, recursive: true); } catch { }
            throw;
        }
    }

    public void Uninstall(string pluginId)
    {
        if (!ExternalPluginValidator.IsValidId(pluginId))
            throw new ArgumentException("插件标识无效。", nameof(pluginId));
        if (!Directory.Exists(PluginsRootDirectory) || IsReparsePoint(PluginsRootDirectory)) return;
        var targetDir = Path.Combine(PluginsRootDirectory, pluginId);
        EnsureInsideRoot(PluginsRootDirectory, targetDir);
        if (!Directory.Exists(targetDir)) return;
        if (IsReparsePoint(targetDir)) throw new IOException("拒绝删除符号链接目录。");
        Directory.Delete(targetDir, recursive: true);
    }

    private (ExternalPluginManifest Manifest, string ScriptRelativePath) ReadManifestFromSource(string sourcePath)
    {
        var fullSource = Path.GetFullPath(sourcePath.Trim());
        if (File.Exists(fullSource) && fullSource.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
        {
            using var archive = ZipFile.OpenRead(fullSource);
            var (prefix, manifestEntry) = LocateZipManifest(archive);
            if (manifestEntry.Length > MaximumManifestBytes)
                throw new InvalidDataException("manifest.json 体积超过限制。");
            using var reader = new StreamReader(manifestEntry.Open(), Encoding.UTF8);
            var manifest = ParseAndValidateManifest(reader.ReadToEnd());
            var expectedEntry = prefix + manifest.Entry.Replace('\\', '/');
            var scriptEntry = archive.Entries.FirstOrDefault(e => string.Equals(NormalizeZipPath(e.FullName), expectedEntry, StringComparison.OrdinalIgnoreCase));
            if (scriptEntry is null) throw new InvalidDataException($"插件包缺少入口脚本：{manifest.Entry}");
            if (scriptEntry.Length > MaximumScriptBytes) throw new InvalidDataException("插件入口脚本体积超过限制。");
            return (manifest, manifest.Entry);
        }

        var sourceDir = File.Exists(fullSource)
            ? (Path.GetFileName(fullSource).Equals("manifest.json", StringComparison.OrdinalIgnoreCase)
                ? Path.GetDirectoryName(fullSource)!
                : throw new InvalidDataException("仅支持导入 .zip 插件包或 manifest.json。"))
            : fullSource;
        var loaded = LoadValidatedPlugin(sourceDir);
        return (loaded.Manifest, loaded.Manifest.Entry);
    }

    private static InstalledExternalPlugin LoadValidatedPlugin(string pluginDir)
    {
        var fullDir = Path.GetFullPath(pluginDir);
        var manifestPath = Path.Combine(fullDir, "manifest.json");
        if (!File.Exists(manifestPath) || IsReparsePoint(manifestPath))
            throw new InvalidDataException("缺少有效的 manifest.json。");
        if (new FileInfo(manifestPath).Length > MaximumManifestBytes)
            throw new InvalidDataException("manifest.json 体积超过 64 KB 限制。");
        var manifest = ParseAndValidateManifest(File.ReadAllText(manifestPath, Encoding.UTF8));
        var scriptPath = Path.GetFullPath(Path.Combine(fullDir, manifest.Entry.Replace('/', Path.DirectorySeparatorChar)));
        EnsureInsideRoot(fullDir, scriptPath);
        if (!File.Exists(scriptPath) || IsReparsePoint(scriptPath))
            throw new InvalidDataException($"找不到入口脚本：{manifest.Entry}");
        if (new FileInfo(scriptPath).Length > MaximumScriptBytes)
            throw new InvalidDataException("插件入口脚本体积超过 256 KB 限制。");
        return new(manifest, fullDir, scriptPath, manifest.Permissions.ComputeFingerprint());
    }

    private static ExternalPluginManifest ParseAndValidateManifest(string json)
    {
        var manifest = JsonSerializer.Deserialize<ExternalPluginManifest>(json, JsonOptions)
            ?? throw new InvalidDataException("无法解析 manifest.json。");
        ExternalPluginValidator.ValidateManifest(manifest);
        return manifest;
    }

    private static (string Prefix, ZipArchiveEntry ManifestEntry) LocateZipManifest(ZipArchive archive)
    {
        var direct = archive.Entries.FirstOrDefault(e => string.Equals(NormalizeZipPath(e.FullName), "manifest.json", StringComparison.OrdinalIgnoreCase));
        if (direct is not null) return ("", direct);
        var nested = archive.Entries
            .Where(e =>
            {
                var p = NormalizeZipPath(e.FullName);
                var parts = p.Split('/');
                return parts.Length == 2 && string.Equals(parts[1], "manifest.json", StringComparison.OrdinalIgnoreCase);
            }).ToArray();
        if (nested.Length == 1)
        {
            var top = NormalizeZipPath(nested[0].FullName).Split('/')[0] + "/";
            return (top, nested[0]);
        }
        throw new InvalidDataException("插件压缩包根目录（或唯一顶层文件夹）中缺少 manifest.json。");
    }

    private static void ExtractValidatedZip(string zipPath, string destinationDir)
    {
        using var archive = ZipFile.OpenRead(zipPath);
        var (prefix, _) = LocateZipManifest(archive);
        var fileCount = 0;
        long totalBytes = 0;
        foreach (var entry in archive.Entries)
        {
            if (string.IsNullOrEmpty(entry.Name)) continue;
            var normalized = NormalizeZipPath(entry.FullName);
            if (prefix.Length > 0)
            {
                if (!normalized.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) continue;
                normalized = normalized[prefix.Length..];
            }
            if (string.IsNullOrEmpty(normalized) || normalized.Contains("..", StringComparison.Ordinal) || normalized.Contains(':'))
                throw new InvalidDataException($"插件包包含非法路径：{entry.FullName}");
            if (++fileCount > MaximumPackageFiles)
                throw new InvalidDataException($"插件包文件数超过上限（{MaximumPackageFiles}）。");
            totalBytes += entry.Length;
            if (totalBytes > MaximumPackageTotalBytes)
                throw new InvalidDataException("插件包解压体积超过 2 MB 限制。");
            var target = Path.GetFullPath(Path.Combine(destinationDir, normalized.Replace('/', Path.DirectorySeparatorChar)));
            EnsureInsideRoot(destinationDir, target);
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            using var src = entry.Open();
            using var dst = File.Create(target);
            CopyBounded(src, dst, MaximumPackageTotalBytes);
        }
    }

    private static void CopyValidatedDirectory(string sourceDir, string destinationDir)
    {
        var fullSource = Path.GetFullPath(sourceDir);
        if (IsReparsePoint(fullSource)) throw new IOException("源插件目录不能是符号链接。");
        var files = Directory.GetFiles(fullSource, "*", SearchOption.AllDirectories);
        if (files.Length > MaximumPackageFiles)
            throw new InvalidDataException($"插件目录文件数超过上限（{MaximumPackageFiles}）。");
        long totalBytes = 0;
        foreach (var file in files)
        {
            if (IsReparsePoint(file)) continue;
            var info = new FileInfo(file);
            totalBytes += info.Length;
            if (totalBytes > MaximumPackageTotalBytes)
                throw new InvalidDataException("插件目录总大小超过 2 MB 限制。");
            var relative = Path.GetRelativePath(fullSource, file);
            var target = Path.GetFullPath(Path.Combine(destinationDir, relative));
            EnsureInsideRoot(destinationDir, target);
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(file, target, overwrite: true);
        }
    }

    private static void CopyBounded(Stream source, Stream destination, long maxBytes)
    {
        var buffer = new byte[8192];
        long written = 0;
        int read;
        while ((read = source.Read(buffer, 0, buffer.Length)) > 0)
        {
            written += read;
            if (written > maxBytes) throw new InvalidDataException("插件包条目实际大小超过安全上限。");
            destination.Write(buffer, 0, read);
        }
    }

    private static string NormalizeZipPath(string path) => path.Replace('\\', '/').TrimStart('/');

    private static bool IsReparsePoint(string path)
    {
        try { return (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0; }
        catch { return false; }
    }

    private static void EnsureInsideRoot(string root, string candidate)
    {
        var prefix = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        if (!Path.GetFullPath(candidate).StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("路径超出插件目录范围。");
    }
}

public sealed class InMemoryExternalPluginStore : IExternalPluginStore
{
    public string PluginsRootDirectory => "";
    public ExternalPluginDiscoveryResult Discover() => new([], []);
    public ExternalPluginImportPreview InspectPackage(string sourcePath) => throw new InvalidOperationException("演示模式不支持导入外部插件。");
    public InstalledExternalPlugin ImportPackage(string sourcePath) => throw new InvalidOperationException("演示模式不支持导入外部插件。");
    public void Uninstall(string pluginId) => throw new InvalidOperationException("演示模式不支持卸载外部插件。");
}

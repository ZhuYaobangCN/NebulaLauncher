using NebulaLauncher.Core.Plugins;

namespace NebulaLauncher.Application.Plugins;

public sealed record PluginCardSection(
    string Label,
    string Primary,
    string Secondary = "",
    string Badge = "",
    double? Progress = null,
    bool Warning = false);

public sealed record PluginCardDisplay(
    string Title,
    IReadOnlyList<PluginCardSection> Sections,
    string Footer,
    bool Warning = false,
    string? Error = null)
{
    public const int MaximumSections = 6;

    public static PluginCardDisplay Loading(string title, int intervalSeconds) =>
        new(title, [], $"等待查询 · 每 {FormatInterval(intervalSeconds)}");

    public static PluginCardDisplay ErrorDisplay(string title, string message) =>
        new(title, [], "", Warning: true, Error: message);

    public static string FormatInterval(int seconds) =>
        seconds >= 60 && seconds % 60 == 0 ? $"{seconds / 60} 分钟" : $"{seconds} 秒";
}

public sealed record InstalledExternalPlugin(
    ExternalPluginManifest Manifest,
    string InstallDirectory,
    string EntryScriptPath,
    string PermissionFingerprint);

public sealed record ExternalPluginDiscoveryResult(
    IReadOnlyList<InstalledExternalPlugin> Plugins,
    IReadOnlyList<string> Warnings);

public sealed record ExternalPluginImportPreview(
    ExternalPluginManifest Manifest,
    string PermissionFingerprint,
    bool IsUpgrade);

public interface IExternalPluginStore
{
    string PluginsRootDirectory { get; }
    ExternalPluginDiscoveryResult Discover();
    ExternalPluginImportPreview InspectPackage(string sourcePath);
    InstalledExternalPlugin ImportPackage(string sourcePath);
    void Uninstall(string pluginId);
}

public interface IExternalPluginRuntime : IDisposable
{
    Task<PluginCardDisplay> ExecuteAsync(
        InstalledExternalPlugin plugin,
        ExternalPluginInstanceState state,
        CancellationToken cancellationToken = default);
}

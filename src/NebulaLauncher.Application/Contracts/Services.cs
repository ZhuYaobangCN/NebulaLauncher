using NebulaLauncher.Core.Models;

namespace NebulaLauncher.Application.Contracts;

public interface ILauncherStore
{
    Task InitializeAsync(CancellationToken cancellationToken = default);
    Task<CatalogSnapshot> LoadCatalogAsync(CancellationToken cancellationToken = default);
    Task SaveCatalogAsync(CatalogSnapshot catalog, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<UserCustomization>> LoadCustomizationsAsync(CancellationToken cancellationToken = default);
    Task SaveCustomizationAsync(UserCustomization customization, CancellationToken cancellationToken = default);
    Task SaveCustomizationsAsync(IReadOnlyList<UserCustomization> customizations, CancellationToken cancellationToken = default);
    Task<LauncherSettings?> LoadSettingsAsync(CancellationToken cancellationToken = default);
    Task SaveSettingsAsync(LauncherSettings settings, CancellationToken cancellationToken = default);
    Task SaveSnapshotAsync(CatalogSnapshot catalog, IReadOnlyList<UserCustomization> customizations, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException("此存储不支持目录和配置的原子导入。");
}

public sealed record DiscoveryExclusion(string ItemId, string Name, string Reason);
public sealed record DiscoveryResult(IReadOnlyList<LauncherItem> Items, IReadOnlyList<string> Warnings,
    IReadOnlyList<DiscoveryExclusion>? Exclusions = null, IReadOnlyList<string>? RefreshedSourceIds = null);

public interface IApplicationIconProvider
{
    Task<byte[]?> GetIconAsync(LaunchTarget target, CancellationToken cancellationToken = default);
}

public interface IApplicationDiscovery
{
    Task<DiscoveryResult> DiscoverAsync(IReadOnlyList<ApplicationSource> sources, CancellationToken cancellationToken = default);
}

public interface IApplicationLauncher
{
    void Launch(LauncherItem item);
}

public interface IGlobalHotkey : IDisposable
{
    event EventHandler? Pressed;
    bool TryRegister(nint windowHandle, HotkeyGesture gesture, out string? error);
}

public interface IPointerController
{
    bool MoveTo(int physicalX, int physicalY);
}

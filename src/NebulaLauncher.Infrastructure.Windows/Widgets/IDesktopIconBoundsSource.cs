namespace NebulaLauncher.Infrastructure.Windows.Widgets;

internal readonly record struct DesktopIconBounds(int Left, int Top, int Right, int Bottom);

/// <summary>Read-only geometry. Never retains desktop file names, paths or automation elements.</summary>
internal interface IDesktopIconBoundsSource : IDisposable
{
    event Action? Changed;
    Task<IReadOnlyList<DesktopIconBounds>> ReadAsync(CancellationToken cancellationToken);
}

namespace NebulaLauncher.Application.Contracts;

// Wallpaper resources are owned relative paths; no platform image type crosses this boundary.
public interface IWallpaperStore
{
    Task<string> CaptureAsync(string sourcePath, CancellationToken cancellationToken = default);
    Task<byte[]?> ReadAsync(string storedPath, CancellationToken cancellationToken = default);
    Task DeleteAsync(string storedPath, CancellationToken cancellationToken = default);
}

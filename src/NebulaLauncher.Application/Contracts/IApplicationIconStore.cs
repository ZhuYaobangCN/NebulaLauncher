namespace NebulaLauncher.Application.Contracts;

// Captured icons are relative to the active data root; no platform image type crosses this boundary.
public interface IApplicationIconStore
{
    Task<string> CaptureAsync(string sourcePath, CancellationToken cancellationToken = default);
    Task<byte[]?> ReadAsync(string storedPath, CancellationToken cancellationToken = default);
    Task DeleteAsync(string storedPath, CancellationToken cancellationToken = default);
}

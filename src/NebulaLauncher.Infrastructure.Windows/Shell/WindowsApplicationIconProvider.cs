using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media.Imaging;
using NebulaLauncher.Application.Catalog;
using NebulaLauncher.Application.Contracts;
using NebulaLauncher.Core.Models;

namespace NebulaLauncher.Infrastructure.Windows.Shell;

public sealed class WindowsApplicationIconProvider(ShellStaWorker worker, string cacheDirectory) : IApplicationIconProvider
{
    private readonly string _cacheDirectory = Path.GetFullPath(cacheDirectory);
    private readonly Dictionary<string, byte[]> _memory = new(StringComparer.Ordinal);
    private readonly WindowsRegisteredApplications _registeredApplications = new();

    public Task<byte[]?> GetIconAsync(LaunchTarget target, CancellationToken cancellationToken = default) =>
        worker.RunAsync(() => ReadOnShellThread(target), cancellationToken);

    internal byte[]? ReadOnShellThread(LaunchTarget target, ShortcutMetadata? metadata = null)
    {
        try
        {
            if (RegisteredApplicationIdentity.TryGetAppId(target, out var appId))
            {
                // Refresh Shell imagery on a new process; do not freeze an old package version's resource in the disk cache.
                var registeredKey = "registered:" + appId.ToUpperInvariant();
                if (_memory.TryGetValue(registeredKey, out var registeredIcon)) return registeredIcon;
                var bytes = _registeredApplications.GetIcon(appId);
                if (bytes is not null) _memory[registeredKey] = bytes;
                return bytes;
            }
            if (target.Kind is LaunchTargetKind.Uri or LaunchTargetKind.ShellItem || target.Value.StartsWith(@"\\", StringComparison.Ordinal)) return null;
            metadata ??= WindowsShortcutInspector.Read(target.Value);
            if (metadata.TargetPath.StartsWith(@"\\", StringComparison.Ordinal) || metadata.IconPath.StartsWith(@"\\", StringComparison.Ordinal)) return null;
            var fingerprint = $"png-v2-64|{target.Value}|{Stamp(target.Value)}|{metadata.TargetPath}|{Stamp(metadata.TargetPath)}|{metadata.IconPath}|{Stamp(metadata.IconPath)}|{metadata.IconIndex}";
            var key = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(fingerprint)));
            if (_memory.TryGetValue(key, out var cached)) return cached;
            var cachePath = Path.Combine(_cacheDirectory, key + ".png");
            if (File.Exists(cachePath))
            {
                try
                {
                    var bytes = File.ReadAllBytes(cachePath);
                    using var stream = new MemoryStream(bytes);
                    _ = BitmapFrame.Create(stream, BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
                    _memory[key] = bytes;
                    return bytes;
                }
                catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or
                    NotSupportedException or ArgumentException or InvalidOperationException or FormatException or COMException) { }
            }
            var icon = nint.Zero;
            var small = nint.Zero;
            try
            {
                if (!string.IsNullOrEmpty(metadata.IconPath) && File.Exists(metadata.IconPath))
                    icon = ExtractSizedIcon(metadata.IconPath, metadata.IconIndex);
                if (icon == 0 && !string.IsNullOrEmpty(metadata.IconPath) && File.Exists(metadata.IconPath))
                    _ = ExtractIconEx(metadata.IconPath, metadata.IconIndex, out icon, out small, 1);
                if (icon == 0 && small != 0) { icon = small; small = 0; }
                if (icon == 0 && Path.GetExtension(metadata.TargetPath).ToLowerInvariant() is ".exe" or ".dll" && File.Exists(metadata.TargetPath))
                {
                    icon = ExtractSizedIcon(metadata.TargetPath, 0);
                    if (icon == 0) _ = ExtractIconEx(metadata.TargetPath, 0, out icon, out small, 1);
                    if (icon == 0 && small != 0) { icon = small; small = 0; }
                }
                if (icon == 0)
                {
                    var info = new ShellFileInfo();
                    _ = SHGetFileInfo(target.Value, 0, ref info, (uint)Marshal.SizeOf<ShellFileInfo>(), 0x100);
                    icon = info.Icon;
                }
                if (icon == 0) return null;
                var source = Imaging.CreateBitmapSourceFromHIcon(icon, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
                var encoder = new PngBitmapEncoder();
                encoder.Frames.Add(BitmapFrame.Create(source));
                using var buffer = new MemoryStream();
                encoder.Save(buffer);
                var result = buffer.ToArray();
                _memory[key] = result;
                try { Directory.CreateDirectory(_cacheDirectory); File.WriteAllBytes(cachePath, result); }
                catch (Exception exception) when (exception is IOException or UnauthorizedAccessException) { }
                return result;
            }
            finally
            {
                if (icon != 0) _ = DestroyIcon(icon);
                if (small != 0 && small != icon) _ = DestroyIcon(small);
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or COMException or
            ArgumentException or InvalidOperationException or NotSupportedException or FormatException) { return null; }
    }

    private static long Stamp(string path)
    {
        try
        {
            if (string.IsNullOrEmpty(path) || !Path.IsPathFullyQualified(path)) return 0;
            return File.GetLastWriteTimeUtc(path).Ticks;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        { return 0; }
    }

    private static nint ExtractSizedIcon(string path, int index)
    {
        var result = SHDefExtractIcon(path, index, 0, out var icon, nint.Zero, 64);
        if (result == 0) return icon;
        if (icon != 0) _ = DestroyIcon(icon);
        return 0;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct ShellFileInfo
    {
        public nint Icon;
        public int IconIndex;
        public uint Attributes;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string DisplayName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 80)] public string TypeName;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, EntryPoint = "SHGetFileInfoW")]
    private static extern nint SHGetFileInfo(string path, uint attributes, ref ShellFileInfo info, uint size, uint flags);
    [DllImport("shell32.dll", CharSet = CharSet.Unicode, EntryPoint = "ExtractIconExW")]
    private static extern uint ExtractIconEx(string path, int index, out nint large, out nint small, uint count);
    [DllImport("shell32.dll", CharSet = CharSet.Unicode, EntryPoint = "SHDefExtractIconW")]
    private static extern int SHDefExtractIcon(string path, int index, uint flags, out nint large, nint small, uint size);
    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)] private static extern bool DestroyIcon(nint icon);
}

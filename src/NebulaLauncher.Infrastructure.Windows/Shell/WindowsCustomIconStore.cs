using System.Text.RegularExpressions;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using NebulaLauncher.Application.Contracts;

namespace NebulaLauncher.Infrastructure.Windows.Shell;

public sealed class WindowsCustomIconStore(string dataRoot) : IApplicationIconStore
{
    private const int MaximumFileBytes = 8 * 1024 * 1024;
    private readonly string _dataRoot = Path.GetFullPath(dataRoot);
    private static readonly Regex ManagedPath = new(@"\Ashortcuts/icons/custom/[A-Za-z0-9-]{1,128}\.png\z", RegexOptions.CultureInvariant);

    public Task<string> CaptureAsync(string sourcePath, CancellationToken cancellationToken = default) => Task.Run(() =>
    {
        cancellationToken.ThrowIfCancellationRequested();
        var source = Path.GetFullPath(sourcePath);
        if (!new[] { ".png", ".jpg", ".jpeg", ".ico" }.Contains(Path.GetExtension(source), StringComparer.OrdinalIgnoreCase))
            throw new InvalidDataException("请选择 PNG、JPG 或 ICO 图片。");
        var info = new FileInfo(source);
        if (!info.Exists || info.Length > MaximumFileBytes) throw new InvalidDataException("图片不存在或超过 8 MiB。");
        var bytes = ReadBounded(source);
        var png = NormalizePng(bytes);
        cancellationToken.ThrowIfCancellationRequested();
        var relative = "shortcuts/icons/custom/" + Guid.NewGuid().ToString("N") + ".png";
        var destination = ResolveManagedPath(_dataRoot, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
        destination = ResolveManagedPath(_dataRoot, relative); // Recheck after creating the directory.
        var created = false;
        try
        {
            using var output = new FileStream(destination, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            created = true;
            output.Write(png);
        }
        catch
        {
            if (created) try { File.Delete(ResolveManagedPath(_dataRoot, relative)); } catch (IOException) { } catch (UnauthorizedAccessException) { }
            throw;
        }
        return relative;
    }, cancellationToken);

    public Task<byte[]?> ReadAsync(string storedPath, CancellationToken cancellationToken = default) => Task.Run<byte[]?>(() =>
    {
        cancellationToken.ThrowIfCancellationRequested();
        try
        {
            var path = ResolveManagedPath(_dataRoot, storedPath);
            if (!File.Exists(path) || new FileInfo(path).Length > MaximumFileBytes) return null;
            var bytes = ReadBounded(path);
            return NormalizePng(bytes);
        }
        catch (Exception exception) when (exception is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException or NotSupportedException or InvalidOperationException or FormatException)
        { return null; }
    }, cancellationToken);

    public Task DeleteAsync(string storedPath, CancellationToken cancellationToken = default) => Task.Run(() =>
    {
        cancellationToken.ThrowIfCancellationRequested();
        File.Delete(ResolveManagedPath(_dataRoot, storedPath));
    }, cancellationToken);

    internal static string ResolveManagedPath(string root, string storedPath)
    {
        var relative = storedPath.Replace('\\', '/');
        if (!ManagedPath.IsMatch(relative)) throw new InvalidDataException("自定义图标路径无效。");
        var absoluteRoot = Path.GetFullPath(root);
        var candidate = Path.Combine(absoluteRoot, relative.Replace('/', Path.DirectorySeparatorChar));
        var current = absoluteRoot;
        if (Directory.Exists(current) && (File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0)
            throw new InvalidDataException("图标目录不能是目录链接。");
        foreach (var component in relative.Split('/'))
        {
            current = Path.Combine(current, component);
            if ((File.Exists(current) || Directory.Exists(current)) && (File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0)
                throw new InvalidDataException("图标路径不能包含目录链接。");
        }
        return candidate;
    }

    internal static byte[] NormalizePng(byte[] bytes)
    {
        if (bytes.Length == 0 || bytes.Length > MaximumFileBytes) throw new InvalidDataException("图片数据为空或过大。");
        using var input = new MemoryStream(bytes);
        var decoder = BitmapDecoder.Create(input, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnDemand);
        if (decoder is not PngBitmapDecoder and not JpegBitmapDecoder and not IconBitmapDecoder)
            throw new InvalidDataException("请选择 PNG、JPG 或 ICO 图片。");
        var frame = decoder.Frames.OrderByDescending(f => Math.Min(f.PixelWidth, 256) * Math.Min(f.PixelHeight, 256)).FirstOrDefault()
            ?? throw new InvalidDataException("图片没有可用帧。");
        if (frame.PixelWidth is < 1 or > 8192 || frame.PixelHeight is < 1 or > 8192 || (long)frame.PixelWidth * frame.PixelHeight > 32L * 1024 * 1024)
            throw new InvalidDataException("图片分辨率过大。");
        BitmapSource source = frame;
        var scale = Math.Min(1, 256d / Math.Max(frame.PixelWidth, frame.PixelHeight));
        if (scale < 1) source = new TransformedBitmap(frame, new ScaleTransform(scale, scale));
        var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(source));
        using var output = new MemoryStream(); encoder.Save(output); return output.ToArray();
    }

    private static byte[] ReadBounded(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (stream.Length > MaximumFileBytes) throw new InvalidDataException("图片超过 8 MiB。");
        var bytes = new byte[checked((int)stream.Length)]; stream.ReadExactly(bytes);
        if (stream.ReadByte() != -1) throw new InvalidDataException("图片在读取时发生变化。");
        return bytes;
    }
}

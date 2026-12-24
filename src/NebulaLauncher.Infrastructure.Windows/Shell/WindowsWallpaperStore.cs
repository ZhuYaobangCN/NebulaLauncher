using System.Buffers.Binary;
using System.IO.Compression;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using NebulaLauncher.Application.Contracts;

namespace NebulaLauncher.Infrastructure.Windows.Shell;

public sealed class WindowsWallpaperStore(string dataRoot) : IWallpaperStore
{
    private const int MaximumFileBytes = 64 * 1024 * 1024;
    private const int MaximumInputEdge = 16384;
    private const long MaximumInputPixels = 64L * 1024 * 1024;
    private const int MaximumStoredEdge = 4096;
    private readonly string _dataRoot = Path.GetFullPath(dataRoot);
    private static readonly Regex ManagedPath = new(@"\Awallpapers/custom/[a-fA-F0-9]{32}\.png\z", RegexOptions.CultureInvariant);
    private static readonly uint[] PngCrcTable = CreatePngCrcTable();

    public Task<string> CaptureAsync(string sourcePath, CancellationToken cancellationToken = default) => Task.Run(async () =>
    {
        cancellationToken.ThrowIfCancellationRequested();
        var source = Path.GetFullPath(sourcePath);
        var extension = Path.GetExtension(source);
        if (!new[] { ".png", ".jpg", ".jpeg", ".bmp" }.Contains(extension, StringComparer.OrdinalIgnoreCase))
            throw new InvalidDataException("请选择 PNG、JPG 或 BMP 图片。");
        var png = NormalizePng(ReadBounded(source, cancellationToken), extension, cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        var relative = "wallpapers/custom/" + Guid.NewGuid().ToString("N") + ".png";
        var destination = ResolveManagedPath(_dataRoot, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
        destination = ResolveManagedPath(_dataRoot, relative);
        var created = false;
        try
        {
            await using (var output = new FileStream(destination, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                81920, FileOptions.Asynchronous))
            {
                created = true;
                await output.WriteAsync(png, cancellationToken);
                await output.FlushAsync(cancellationToken);
            }
            cancellationToken.ThrowIfCancellationRequested();
            return relative;
        }
        catch
        {
            if (created)
            {
                try { File.Delete(ResolveManagedPath(_dataRoot, relative)); }
                catch (IOException) { }
                catch (InvalidDataException) { }
                catch (UnauthorizedAccessException) { }
            }
            throw;
        }
    }, cancellationToken);

    public Task<byte[]?> ReadAsync(string storedPath, CancellationToken cancellationToken = default) => Task.Run<byte[]?>(() =>
    {
        cancellationToken.ThrowIfCancellationRequested();
        try
        {
            var path = ResolveManagedPath(_dataRoot, storedPath);
            var png = ReadBounded(path, cancellationToken);
            ValidateStoredPng(png, cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            return png;
        }
        catch (Exception exception) when (exception is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException
            or NotSupportedException or InvalidOperationException or FormatException or System.Runtime.InteropServices.COMException)
        { return null; }
    }, cancellationToken);

    public Task DeleteAsync(string storedPath, CancellationToken cancellationToken = default) => Task.Run(() =>
    {
        cancellationToken.ThrowIfCancellationRequested();
        File.Delete(ResolveManagedPath(_dataRoot, storedPath));
    }, cancellationToken);

    internal static string ResolveManagedPath(string root, string storedPath)
    {
        ArgumentException.ThrowIfNullOrEmpty(storedPath);
        var relative = storedPath.Replace('\\', '/');
        if (!ManagedPath.IsMatch(relative)) throw new InvalidDataException("自选壁纸路径无效。");
        var candidate = Path.GetFullPath(Path.Combine(Path.GetFullPath(root), relative.Replace('/', Path.DirectorySeparatorChar)));
        var volumeRoot = Path.GetPathRoot(candidate)!;
        var current = volumeRoot;
        foreach (var component in candidate[volumeRoot.Length..].Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries))
        {
            current = Path.Combine(current, component);
            FileAttributes attributes;
            try { attributes = File.GetAttributes(current); }
            catch (FileNotFoundException) { break; }
            catch (DirectoryNotFoundException) { break; }
            if ((attributes & FileAttributes.ReparsePoint) != 0)
                throw new InvalidDataException("壁纸路径不能包含目录链接。");
        }
        return candidate;
    }

    private static byte[] NormalizePng(byte[] bytes, string extension, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (extension.Equals(".png", StringComparison.OrdinalIgnoreCase))
            ValidatePngData(bytes, MaximumInputEdge, cancellationToken);
        using var input = new MemoryStream(bytes, writable: false);
        var decoder = BitmapDecoder.Create(input, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnDemand);
        var accepted = extension.ToLowerInvariant() switch
        {
            ".png" => decoder is PngBitmapDecoder,
            ".jpg" or ".jpeg" => decoder is JpegBitmapDecoder,
            ".bmp" => decoder is BmpBitmapDecoder,
            _ => false
        };
        if (!accepted) throw new InvalidDataException("图片格式与文件扩展名不符。");
        var frame = decoder.Frames.FirstOrDefault() ?? throw new InvalidDataException("图片没有可用帧。");
        if (frame.PixelWidth is < 1 or > MaximumInputEdge || frame.PixelHeight is < 1 or > MaximumInputEdge
            || (long)frame.PixelWidth * frame.PixelHeight > MaximumInputPixels)
            throw new InvalidDataException("壁纸分辨率过大，请使用不超过 16384 像素、总像素不超过 64 Mi 的图片。");
        BitmapSource source = frame;
        var scale = Math.Min(1, (double)MaximumStoredEdge / Math.Max(frame.PixelWidth, frame.PixelHeight));
        if (scale < 1) source = new TransformedBitmap(frame, new ScaleTransform(scale, scale));
        cancellationToken.ThrowIfCancellationRequested();
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(source));
        using var output = new BoundedPngStream();
        encoder.Save(output);
        cancellationToken.ThrowIfCancellationRequested();
        return output.ToArray();
    }

    private static void ValidateStoredPng(byte[] bytes, CancellationToken cancellationToken)
    {
        ValidatePngData(bytes, MaximumStoredEdge, cancellationToken);
        using var input = new MemoryStream(bytes, writable: false);
        var decoder = BitmapDecoder.Create(input, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnDemand);
        if (decoder is not PngBitmapDecoder || decoder.Frames.Count != 1)
            throw new InvalidDataException("已保存的壁纸不是静态 PNG 图片。");
        var frame = decoder.Frames[0];
        if (frame.PixelWidth is < 1 or > MaximumStoredEdge || frame.PixelHeight is < 1 or > MaximumStoredEdge)
            throw new InvalidDataException("已保存的壁纸分辨率无效。");
        // Decode every pixel to catch corrupt payloads without re-encoding on each startup.
        var source = new FormatConvertedBitmap(frame, PixelFormats.Pbgra32, null, 0);
        var stride = checked(frame.PixelWidth * 4);
        const int maximumRows = 64;
        var pixels = new byte[checked(stride * Math.Min(maximumRows, frame.PixelHeight))];
        for (var top = 0; top < frame.PixelHeight; top += maximumRows)
        {
            cancellationToken.ThrowIfCancellationRequested();
            source.CopyPixels(new Int32Rect(0, top, frame.PixelWidth, Math.Min(maximumRows, frame.PixelHeight - top)), pixels, stride, 0);
        }
    }

    private static void ValidatePngData(byte[] bytes, int maximumEdge, CancellationToken cancellationToken)
    {
        if (bytes.Length < 33 || !bytes.AsSpan(0, 8).SequenceEqual(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 }))
            throw new InvalidDataException("PNG 图片头无效。");
        var width = 0;
        var height = 0;
        var bitsPerPixel = 0;
        var interlaced = false;
        var hasHeader = false;
        var hasData = false;
        var dataEnded = false;
        var hasEnd = false;
        using var compressed = new MemoryStream(Math.Min(bytes.Length, 256 * 1024));
        for (var position = 8; position < bytes.Length;)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (bytes.Length - position < 12) throw new InvalidDataException("PNG 图片块不完整。");
            var length = BinaryPrimitives.ReadUInt32BigEndian(bytes.AsSpan(position, 4));
            if (length > (uint)(bytes.Length - position - 12)) throw new InvalidDataException("PNG 图片块不完整。");
            var size = checked((int)length);
            var type = bytes.AsSpan(position + 4, 4);
            var data = bytes.AsSpan(position + 8, size);
            if (PngCrc(bytes.AsSpan(position + 4, size + 4)) != BinaryPrimitives.ReadUInt32BigEndian(bytes.AsSpan(position + 8 + size, 4)))
                throw new InvalidDataException("PNG 图片块校验失败。");
            if (type.SequenceEqual("IHDR"u8))
            {
                if (hasHeader || position != 8 || size != 13) throw new InvalidDataException("PNG 图片头无效。");
                var unsignedWidth = BinaryPrimitives.ReadUInt32BigEndian(data[..4]);
                var unsignedHeight = BinaryPrimitives.ReadUInt32BigEndian(data.Slice(4, 4));
                if (unsignedWidth is < 1 || unsignedWidth > maximumEdge || unsignedHeight is < 1 || unsignedHeight > maximumEdge
                    || (long)unsignedWidth * unsignedHeight > MaximumInputPixels)
                    throw new InvalidDataException("PNG 壁纸分辨率过大。");
                width = (int)unsignedWidth;
                height = (int)unsignedHeight;
                var depth = data[8];
                var channels = data[9] switch
                {
                    0 when depth is 1 or 2 or 4 or 8 or 16 => 1,
                    2 when depth is 8 or 16 => 3,
                    3 when depth is 1 or 2 or 4 or 8 => 1,
                    4 when depth is 8 or 16 => 2,
                    6 when depth is 8 or 16 => 4,
                    _ => throw new InvalidDataException("PNG 图片颜色格式无效。")
                };
                if (data[10] != 0 || data[11] != 0 || data[12] > 1) throw new InvalidDataException("PNG 图片编码无效。");
                bitsPerPixel = channels * depth;
                interlaced = data[12] == 1;
                hasHeader = true;
            }
            else if (!hasHeader) throw new InvalidDataException("PNG 图片缺少图片头。");
            else if (type.SequenceEqual("IDAT"u8))
            {
                if (dataEnded) throw new InvalidDataException("PNG 图片数据块不连续。");
                compressed.Write(data);
                hasData = true;
            }
            else
            {
                if (hasData) dataEnded = true;
                if (type.SequenceEqual("IEND"u8))
                {
                    if (size != 0 || position + 12 != bytes.Length) throw new InvalidDataException("PNG 图片结尾无效。");
                    hasEnd = true;
                }
            }
            position += size + 12;
        }
        if (!hasHeader || !hasData || !hasEnd || compressed.Length < 6) throw new InvalidDataException("PNG 图片数据不完整。");
        var compressedBytes = compressed.GetBuffer();
        if ((compressedBytes[0] & 15) != 8 || (compressedBytes[0] >> 4) > 7
            || (compressedBytes[1] & 32) != 0 || ((compressedBytes[0] << 8) | compressedBytes[1]) % 31 != 0)
            throw new InvalidDataException("PNG 压缩数据头无效。");
        var expectedChecksum = BinaryPrimitives.ReadUInt32BigEndian(compressedBytes.AsSpan(checked((int)compressed.Length - 4), 4));
        compressed.Position = 0;
        using var decoder = new ZLibStream(compressed, CompressionMode.Decompress, leaveOpen: true);
        var buffer = new byte[64 * 1024];
        uint adlerLow = 1;
        uint adlerHigh = 0;
        ReadPngPass(decoder, width, height, bitsPerPixel, buffer, ref adlerLow, ref adlerHigh, interlaced ? 0 : -1, cancellationToken);
        if (interlaced)
            for (var pass = 1; pass < 7; pass++)
                ReadPngPass(decoder, width, height, bitsPerPixel, buffer, ref adlerLow, ref adlerHigh, pass, cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        if (decoder.ReadByte() != -1 || ((adlerHigh << 16) | adlerLow) != expectedChecksum)
            throw new InvalidDataException("PNG 解压数据校验失败。");
    }

    private static void ReadPngPass(Stream decoder, int width, int height, int bitsPerPixel, byte[] buffer,
        ref uint adlerLow, ref uint adlerHigh, int pass, CancellationToken cancellationToken)
    {
        if (pass >= 0)
        {
            ReadOnlySpan<int> startX = [0, 4, 0, 2, 0, 1, 0];
            ReadOnlySpan<int> startY = [0, 0, 4, 0, 2, 0, 1];
            ReadOnlySpan<int> stepX = [8, 8, 4, 4, 2, 2, 1];
            ReadOnlySpan<int> stepY = [8, 8, 8, 4, 4, 2, 2];
            width = Math.Max(0, (width - startX[pass] + stepX[pass] - 1) / stepX[pass]);
            height = Math.Max(0, (height - startY[pass] + stepY[pass] - 1) / stepY[pass]);
        }
        if (width == 0 || height == 0) return;
        var rowBytes = checked((width * bitsPerPixel + 7) / 8);
        for (var row = 0; row < height; row++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var filter = decoder.ReadByte();
            if (filter is < 0 or > 4) throw new InvalidDataException("PNG 扫描行数据无效。");
            buffer[0] = (byte)filter;
            UpdateAdler(buffer.AsSpan(0, 1), ref adlerLow, ref adlerHigh);
            for (var remaining = rowBytes; remaining > 0;)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var count = decoder.Read(buffer, 0, Math.Min(buffer.Length, remaining));
                if (count == 0) throw new InvalidDataException("PNG 扫描行数据不完整。");
                UpdateAdler(buffer.AsSpan(0, count), ref adlerLow, ref adlerHigh);
                remaining -= count;
            }
        }
    }

    private static void UpdateAdler(ReadOnlySpan<byte> bytes, ref uint low, ref uint high)
    {
        // Modulo in bounded blocks prevents overflow even for 16-bit RGBA input.
        for (var start = 0; start < bytes.Length; start += 5552)
        {
            foreach (var value in bytes.Slice(start, Math.Min(5552, bytes.Length - start)))
            {
                low += value;
                high += low;
            }
            low %= 65521;
            high %= 65521;
        }
    }

    private static uint PngCrc(ReadOnlySpan<byte> bytes)
    {
        var crc = uint.MaxValue;
        foreach (var value in bytes) crc = PngCrcTable[(crc ^ value) & 255] ^ (crc >> 8);
        return ~crc;
    }

    private static uint[] CreatePngCrcTable()
    {
        var table = new uint[256];
        for (var index = 0; index < table.Length; index++)
        {
            var crc = (uint)index;
            for (var bit = 0; bit < 8; bit++) crc = (crc >> 1) ^ (0xEDB88320u & (uint)-(int)(crc & 1));
            table[index] = crc;
        }
        return table;
    }

    private sealed class BoundedPngStream : MemoryStream
    {
        public override void Write(byte[] buffer, int offset, int count)
        {
            CheckSize(Position + count);
            base.Write(buffer, offset, count);
        }

        public override void Write(ReadOnlySpan<byte> buffer)
        {
            CheckSize(Position + buffer.Length);
            base.Write(buffer);
        }

        public override void WriteByte(byte value)
        {
            CheckSize(Position + 1);
            base.WriteByte(value);
        }

        public override void SetLength(long value)
        {
            CheckSize(value);
            base.SetLength(value);
        }

        private static void CheckSize(long value)
        {
            if (value > MaximumFileBytes) throw new InvalidDataException("规范化后的壁纸超过 64 MiB。");
        }
    }

    private static byte[] ReadBounded(string path, CancellationToken cancellationToken)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (stream.Length is < 1 or > MaximumFileBytes) throw new InvalidDataException("壁纸为空或超过 64 MiB。");
        var bytes = new byte[checked((int)stream.Length)];
        var offset = 0;
        while (offset < bytes.Length)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var read = stream.Read(bytes, offset, Math.Min(81920, bytes.Length - offset));
            if (read == 0) throw new EndOfStreamException("壁纸在读取时发生变化。");
            offset += read;
        }
        if (stream.ReadByte() != -1) throw new InvalidDataException("壁纸在读取时发生变化。");
        return bytes;
    }
}

using System.Buffers.Binary;
using System.Diagnostics;
using System.IO.Compression;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using NebulaLauncher.Infrastructure.Windows.Shell;

namespace NebulaLauncher.Tests;

public sealed class WallpaperStoreTests
{
    [Theory]
    [InlineData(".png")]
    [InlineData(".jpg")]
    [InlineData(".jpeg")]
    [InlineData(".bmp")]
    public async Task CaptureOwnsAnIndependentStaticPngAndNeverModifiesTheOriginal(string extension)
    {
        var root = Root();
        var source = Path.Combine(root, "source" + extension);
        var bytes = ImageBytes(extension, 12, 9);
        await File.WriteAllBytesAsync(source, bytes);
        var store = new WindowsWallpaperStore(Path.Combine(root, "data"));

        var captured = await store.CaptureAsync(source);

        Assert.Matches(@"\Awallpapers/custom/[a-f0-9]{32}\.png\z", captured);
        Assert.False(Path.IsPathRooted(captured));
        Assert.Equal(bytes, await File.ReadAllBytesAsync(source));
        File.Delete(source);
        var stored = Assert.IsType<byte[]>(await store.ReadAsync(captured));
        Assert.Equal(await File.ReadAllBytesAsync(Path.Combine(root, "data", captured)), stored);
        Assert.Equal(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 }, stored[..8]);
        var frame = Decode(stored);
        Assert.Equal(12, frame.PixelWidth);
        Assert.Equal(9, frame.PixelHeight);
        await store.DeleteAsync(captured);
        Assert.Null(await store.ReadAsync(captured));
    }

    [Theory]
    [InlineData(3840, 2160, 3840, 2160)]
    [InlineData(8192, 2, 4096, 1)]
    [InlineData(2, 8192, 1, 4096)]
    public async Task CapturePreservesFourKAndProportionallyBoundsLargerImages(int width, int height, int storedWidth, int storedHeight)
    {
        var root = Root();
        var source = Path.Combine(root, "wallpaper.png");
        await File.WriteAllBytesAsync(source, ImageBytes(".png", width, height));
        var store = new WindowsWallpaperStore(root);

        var captured = await store.CaptureAsync(source);

        var frame = Decode((await store.ReadAsync(captured))!);
        Assert.Equal(storedWidth, frame.PixelWidth);
        Assert.Equal(storedHeight, frame.PixelHeight);
    }

    [Theory]
    [InlineData("../outside.png")]
    [InlineData("wallpapers/custom/../../outside.png")]
    [InlineData("C:/outside.png")]
    [InlineData("wallpapers/custom/a.png")]
    [InlineData("wallpapers/custom/00000000000000000000000000000000.exe")]
    [InlineData("wallpapers/custom/00000000000000000000000000000000.png\n")]
    [InlineData("wallpapers/custom/00000000000000000000000000000000.png:extra")]
    [InlineData("shortcuts/icons/custom/00000000000000000000000000000000.png")]
    public async Task ReadAndDeleteCannotEscapeTheOwnedWallpaperPaths(string path)
    {
        var root = Root();
        var outside = Path.Combine(root, "outside.png");
        var bytes = ImageBytes();
        await File.WriteAllBytesAsync(outside, bytes);
        var store = new WindowsWallpaperStore(root);

        Assert.Null(await store.ReadAsync(path));
        await Assert.ThrowsAsync<InvalidDataException>(() => store.DeleteAsync(path));
        Assert.Equal(bytes, await File.ReadAllBytesAsync(outside));
    }

    [Fact]
    public async Task InvalidOrOversizedFilesCreateNoOwnedResource()
    {
        var root = Root();
        var dataRoot = Path.Combine(root, "data");
        var store = new WindowsWallpaperStore(dataRoot);
        var unsupported = Path.Combine(root, "source.gif");
        await File.WriteAllBytesAsync(unsupported, ImageBytes());
        await Assert.ThrowsAsync<InvalidDataException>(() => store.CaptureAsync(unsupported));
        var damaged = Path.Combine(root, "damaged.png");
        await File.WriteAllTextAsync(damaged, "not a picture");
        await Assert.ThrowsAnyAsync<Exception>(() => store.CaptureAsync(damaged));
        var disguised = Path.Combine(root, "disguised.png");
        await File.WriteAllBytesAsync(disguised, ImageBytes(".bmp"));
        await Assert.ThrowsAsync<InvalidDataException>(() => store.CaptureAsync(disguised));
        var empty = Path.Combine(root, "empty.png");
        await File.WriteAllBytesAsync(empty, []);
        await Assert.ThrowsAsync<InvalidDataException>(() => store.CaptureAsync(empty));
        var huge = Path.Combine(root, "huge.png");
        await using (var stream = File.Create(huge)) stream.SetLength(64L * 1024 * 1024 + 1);
        await Assert.ThrowsAsync<InvalidDataException>(() => store.CaptureAsync(huge));

        Assert.False(Directory.Exists(dataRoot));
        Assert.True(File.Exists(disguised));
        Assert.True(File.Exists(damaged));
    }

    [Theory]
    [InlineData(16385, 1)]
    [InlineData(1, 16385)]
    [InlineData(9000, 9000)]
    public async Task HeaderDimensionLimitsRejectDecompressionBombsBeforeCreatingResources(int width, int height)
    {
        var root = Root();
        var source = Path.Combine(root, "oversized-dimensions.png");
        var bytes = ImageBytes();
        BinaryPrimitives.WriteInt32BigEndian(bytes.AsSpan(16, 4), width);
        BinaryPrimitives.WriteInt32BigEndian(bytes.AsSpan(20, 4), height);
        BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(29, 4), Crc32(bytes.AsSpan(12, 17)));
        await File.WriteAllBytesAsync(source, bytes);
        var dataRoot = Path.Combine(root, "data");

        await Assert.ThrowsAsync<InvalidDataException>(() => new WindowsWallpaperStore(dataRoot).CaptureAsync(source));

        Assert.False(Directory.Exists(dataRoot));
    }

    [Fact]
    public async Task MissingDamagedOrDisguisedStoredResourcesFallBackWithoutDeletingTheFile()
    {
        var root = Root();
        var relative = "wallpapers/custom/00000000000000000000000000000000.png";
        var path = Path.Combine(root, relative.Replace('/', Path.DirectorySeparatorChar));
        var store = new WindowsWallpaperStore(root);
        Assert.Null(await store.ReadAsync(relative));
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        await File.WriteAllTextAsync(path, "damaged picture");
        Assert.Null(await store.ReadAsync(relative));
        Assert.True(File.Exists(path));
        await File.WriteAllBytesAsync(path, ImageBytes(".jpg"));
        Assert.Null(await store.ReadAsync(relative));
        Assert.True(File.Exists(path));
    }

    [Fact]
    public async Task StoredPngValidationRejectsCorruptPixelPayloadAndOversizedDimensions()
    {
        var root = Root();
        var relative = "wallpapers/custom/00000000000000000000000000000000.png";
        var path = Path.Combine(root, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var bytes = ImageBytes(".png", 24, 24);
        var position = 8;
        while (!bytes.AsSpan(position + 4, 4).SequenceEqual("IDAT"u8))
            position += 12 + BinaryPrimitives.ReadInt32BigEndian(bytes.AsSpan(position, 4));
        var length = BinaryPrimitives.ReadInt32BigEndian(bytes.AsSpan(position, 4));
        bytes[position + 8] = 0; // Invalid zlib header, with an otherwise valid PNG chunk checksum.
        BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(position + 8 + length, 4), Crc32(bytes.AsSpan(position + 4, 4 + length)));
        await File.WriteAllBytesAsync(path, bytes);
        var store = new WindowsWallpaperStore(root);

        Assert.Null(await store.ReadAsync(relative));
        Assert.Equal(bytes, await File.ReadAllBytesAsync(path));
        var captureRoot = Path.Combine(root, "capture");
        await Assert.ThrowsAsync<InvalidDataException>(() => new WindowsWallpaperStore(captureRoot).CaptureAsync(path));
        Assert.False(Directory.Exists(captureRoot));

        bytes = ImageBytes();
        BinaryPrimitives.WriteInt32BigEndian(bytes.AsSpan(16, 4), 4097);
        BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(29, 4), Crc32(bytes.AsSpan(12, 17)));
        await File.WriteAllBytesAsync(path, bytes);
        Assert.Null(await store.ReadAsync(relative));
        Assert.Equal(bytes, await File.ReadAllBytesAsync(path));
    }

    [Theory]
    [InlineData("chunk-crc")]
    [InlineData("zlib-checksum")]
    [InlineData("truncated-zlib")]
    [InlineData("extra-pixels")]
    public async Task PngIntegrityChecksProtectBothCaptureAndReading(string fault)
    {
        var root = Root();
        var bytes = PngBytes(24, 24, interlaced: false, extraPixelByte: fault == "extra-pixels");
        var position = 33; // The fixture has IHDR, IDAT and IEND only.
        var length = BinaryPrimitives.ReadInt32BigEndian(bytes.AsSpan(position, 4));
        if (fault == "chunk-crc") bytes[position + 8] ^= 1;
        if (fault == "zlib-checksum")
        {
            bytes[position + 8 + length - 1] ^= 1;
            BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(position + 8 + length, 4), Crc32(bytes.AsSpan(position + 4, 4 + length)));
        }
        if (fault == "truncated-zlib")
        {
            using var truncated = new MemoryStream();
            truncated.Write(bytes.AsSpan(0, position));
            WritePngChunk(truncated, "IDAT"u8, bytes.AsSpan(position + 8, length - 1));
            truncated.Write(bytes.AsSpan(position + 12 + length));
            bytes = truncated.ToArray();
        }
        var relative = "wallpapers/custom/00000000000000000000000000000000.png";
        var storedPath = Path.Combine(root, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(storedPath)!);
        await File.WriteAllBytesAsync(storedPath, bytes);

        Assert.Null(await new WindowsWallpaperStore(root).ReadAsync(relative));
        var destination = Path.Combine(root, "capture");
        await Assert.ThrowsAsync<InvalidDataException>(() => new WindowsWallpaperStore(destination).CaptureAsync(storedPath));
        Assert.False(Directory.Exists(destination));
        Assert.Equal(bytes, await File.ReadAllBytesAsync(storedPath));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ValidPngSupportsSplitDataChunksAndInterlacedScanlines(bool interlaced)
    {
        var root = Root();
        var source = Path.Combine(root, "source.png");
        await File.WriteAllBytesAsync(source, PngBytes(9, 5, interlaced, splitData: true));
        var store = new WindowsWallpaperStore(Path.Combine(root, "data"));

        var captured = await store.CaptureAsync(source);
        var frame = Decode((await store.ReadAsync(captured))!);

        Assert.Equal(9, frame.PixelWidth);
        Assert.Equal(5, frame.PixelHeight);
    }

    [Fact]
    public async Task CancelledOperationsDoNotCreateOrDeleteResourcesAndDoNotBecomeMissingReads()
    {
        var root = Root();
        var source = Path.Combine(root, "source.png");
        var bytes = ImageBytes();
        await File.WriteAllBytesAsync(source, bytes);
        var store = new WindowsWallpaperStore(Path.Combine(root, "data"));
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => store.CaptureAsync(source, cancellation.Token));
        Assert.False(Directory.Exists(Path.Combine(root, "data")));
        var captured = await store.CaptureAsync(source);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => store.ReadAsync(captured, cancellation.Token));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => store.DeleteAsync(captured, cancellation.Token));
        Assert.NotNull(await store.ReadAsync(captured));
        Assert.Equal(bytes, await File.ReadAllBytesAsync(source));
    }

    [Theory]
    [InlineData("ancestor")]
    [InlineData("data-root")]
    [InlineData("wallpapers")]
    [InlineData("custom")]
    public async Task OwnedPathsRejectDirectoryLinksAndNeverAccessTheirDestinations(string location)
    {
        var root = Root();
        var dataRoot = Path.Combine(root, "data", "active");
        var external = Path.Combine(root, "external");
        var relative = "wallpapers/custom/00000000000000000000000000000000.png";
        var junction = location switch
        {
            "ancestor" => Path.Combine(root, "data"),
            "data-root" => dataRoot,
            "wallpapers" => Path.Combine(dataRoot, "wallpapers"),
            _ => Path.Combine(dataRoot, "wallpapers", "custom")
        };
        var outsideFile = location switch
        {
            "ancestor" => Path.Combine(external, "active", relative),
            "data-root" => Path.Combine(external, relative),
            "wallpapers" => Path.Combine(external, "custom", "00000000000000000000000000000000.png"),
            _ => Path.Combine(external, "00000000000000000000000000000000.png")
        };
        outsideFile = Path.GetFullPath(outsideFile);
        Directory.CreateDirectory(Path.GetDirectoryName(outsideFile)!);
        var bytes = ImageBytes();
        await File.WriteAllBytesAsync(outsideFile, bytes);
        Directory.CreateDirectory(Path.GetDirectoryName(junction)!);
        await CreateJunctionAsync(junction, external);
        try
        {
            Assert.True((File.GetAttributes(junction) & FileAttributes.ReparsePoint) != 0);
            var source = Path.Combine(root, "source.png");
            await File.WriteAllBytesAsync(source, bytes);
            var store = new WindowsWallpaperStore(dataRoot);

            await Assert.ThrowsAsync<InvalidDataException>(() => store.CaptureAsync(source));
            Assert.Null(await store.ReadAsync(relative));
            await Assert.ThrowsAsync<InvalidDataException>(() => store.DeleteAsync(relative));

            Assert.Equal(bytes, await File.ReadAllBytesAsync(outsideFile));
            Assert.Equal(new[] { outsideFile }, Directory.GetFiles(external, "*", SearchOption.AllDirectories));
        }
        finally
        {
            Assert.StartsWith(root + Path.DirectorySeparatorChar, Path.GetFullPath(junction));
            if ((File.GetAttributes(junction) & FileAttributes.ReparsePoint) != 0)
                Directory.Delete(junction, recursive: false);
        }
        Assert.True(File.Exists(outsideFile));
    }

    private static BitmapFrame Decode(byte[] bytes)
    {
        using var input = new MemoryStream(bytes, writable: false);
        return BitmapDecoder.Create(input, BitmapCreateOptions.None, BitmapCacheOption.OnLoad).Frames[0];
    }

    private static byte[] ImageBytes(string extension = ".png", int width = 2, int height = 3)
    {
        var bitmap = BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgra32, null,
            new byte[checked(width * height * 4)], checked(width * 4));
        BitmapEncoder encoder = extension switch
        {
            ".jpg" or ".jpeg" => new JpegBitmapEncoder(),
            ".bmp" => new BmpBitmapEncoder(),
            _ => new PngBitmapEncoder()
        };
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var output = new MemoryStream();
        encoder.Save(output);
        return output.ToArray();
    }

    private static uint Crc32(ReadOnlySpan<byte> bytes)
    {
        var crc = uint.MaxValue;
        foreach (var value in bytes)
        {
            crc ^= value;
            for (var bit = 0; bit < 8; bit++) crc = (crc >> 1) ^ (0xEDB88320u & (uint)-(int)(crc & 1));
        }
        return ~crc;
    }

    private static byte[] PngBytes(int width, int height, bool interlaced, bool splitData = false, bool extraPixelByte = false)
    {
        using var raw = new MemoryStream();
        int[] startX = [0, 4, 0, 2, 0, 1, 0];
        int[] startY = [0, 0, 4, 0, 2, 0, 1];
        int[] stepX = [8, 8, 4, 4, 2, 2, 1];
        int[] stepY = [8, 8, 8, 4, 4, 2, 2];
        for (var pass = 0; pass < (interlaced ? 7 : 1); pass++)
        {
            var passWidth = interlaced ? Math.Max(0, (width - startX[pass] + stepX[pass] - 1) / stepX[pass]) : width;
            var passHeight = interlaced ? Math.Max(0, (height - startY[pass] + stepY[pass] - 1) / stepY[pass]) : height;
            if (passWidth == 0 || passHeight == 0) continue;
            var row = new byte[1 + passWidth * 4];
            for (var y = 0; y < passHeight; y++) raw.Write(row);
        }
        if (extraPixelByte) raw.WriteByte(1);
        using var compressed = new MemoryStream();
        using (var compressor = new ZLibStream(compressed, CompressionMode.Compress, leaveOpen: true)) compressor.Write(raw.ToArray());
        var payload = compressed.ToArray();
        using var output = new MemoryStream();
        output.Write(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 });
        var header = new byte[13];
        BinaryPrimitives.WriteInt32BigEndian(header.AsSpan(0, 4), width);
        BinaryPrimitives.WriteInt32BigEndian(header.AsSpan(4, 4), height);
        header[8] = 8;
        header[9] = 6;
        header[12] = interlaced ? (byte)1 : (byte)0;
        WritePngChunk(output, "IHDR"u8, header);
        if (splitData)
        {
            WritePngChunk(output, "IDAT"u8, payload.AsSpan(0, 1));
            WritePngChunk(output, "IDAT"u8, []);
            WritePngChunk(output, "IDAT"u8, payload.AsSpan(1));
        }
        else WritePngChunk(output, "IDAT"u8, payload);
        WritePngChunk(output, "IEND"u8, []);
        return output.ToArray();
    }

    private static void WritePngChunk(Stream output, ReadOnlySpan<byte> type, ReadOnlySpan<byte> data)
    {
        Span<byte> value = stackalloc byte[4];
        BinaryPrimitives.WriteInt32BigEndian(value, data.Length);
        output.Write(value);
        output.Write(type);
        output.Write(data);
        using var checksumInput = new MemoryStream();
        checksumInput.Write(type);
        checksumInput.Write(data);
        BinaryPrimitives.WriteUInt32BigEndian(value, Crc32(checksumInput.ToArray()));
        output.Write(value);
    }

    private static async Task CreateJunctionAsync(string path, string target)
    {
        var start = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "cmd.exe"))
        {
            Arguments = $"/d /c mklink /J \"{path}\" \"{target}\"",
            CreateNoWindow = true,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        using var process = Process.Start(start)!;
        await process.WaitForExitAsync();
        Assert.Equal(0, process.ExitCode);
    }

    private static string Root()
    {
        var path = Path.GetFullPath(Path.Combine(Environment.GetEnvironmentVariable("NEBULA_TEST_ROOT") ?? "work/test-data",
            "wallpapers-" + Guid.NewGuid().ToString("N")));
        Directory.CreateDirectory(path);
        return path;
    }
}

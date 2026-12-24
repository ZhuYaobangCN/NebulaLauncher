using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using NebulaLauncher.Application.Catalog;
using NebulaLauncher.Core.Models;
using NebulaLauncher.Infrastructure.Windows.Shell;

namespace NebulaLauncher.Tests;

public sealed class WindowsRegisteredApplicationsBackendTests
{
    private const string AppId = "Fixture.Application_abcd1234!Main";

    [Fact]
    public void EnumerationKeepsNamedPackagedEntrancesWithoutActivatingOrReadingIcons()
    {
        var native = new NativeFixture
        {
            Entries = [new(AppId, " Fixture app "), new(AppId.ToUpperInvariant(), "Duplicate"),
                new("Microsoft.Windows.Explorer", "Desktop registration"), new("Bad!Id!Other", "Invalid"),
                new("Other.Application_abcd1234!Main", " ")]
        };
        var result = new WindowsRegisteredApplications(native).Read();
        var entry = Assert.Single(result);
        Assert.Equal(AppId, entry.AppId); Assert.Equal("Fixture app", entry.Name);
        Assert.Equal(0, native.Activations); Assert.Equal(0, native.IconReads);
    }

    [Fact]
    public void PreCancelledEnumerationDoesNotTouchNativeReader()
    {
        var native = new NativeFixture();
        Assert.ThrowsAny<OperationCanceledException>(() => new WindowsRegisteredApplications(native).Read(new(true)));
        Assert.Equal(0, native.Reads);
    }

    [Fact]
    public void CancellationDuringEnumerationRejectsLateNativeResults()
    {
        using var cancellation = new CancellationTokenSource();
        var native = new NativeFixture { Entries = [new(AppId, "Fixture")], AfterRead = cancellation.Cancel };
        Assert.ThrowsAny<OperationCanceledException>(() => new WindowsRegisteredApplications(native).Read(cancellation.Token));
        Assert.Equal(1, native.Reads);
    }

    [Fact]
    public void EnumerationFailureIsNotMisreportedAsAnEmptyCompleteSource()
    {
        var native = new NativeFixture { ReadFailure = new COMException("Fixture enumeration failure") };
        Assert.Throws<COMException>(() => new WindowsRegisteredApplications(native).Read());
        Assert.Equal(0, native.Activations);
    }

    [Fact]
    public void LaunchActivatesTheAppIdWithItsExactArgumentsWithoutExplorerWrapping()
    {
        var native = new NativeFixture();
        var target = RegisteredApplicationIdentity.CreateTarget(AppId) with { Arguments = "--example \"value with spaces\"" };
        new WindowsRegisteredApplications(native).Launch(target);
        Assert.Equal(1, native.Activations); Assert.Equal(AppId, native.LastAppId);
        Assert.Equal(target.Arguments, native.LastArguments);
    }

    [Theory]
    [InlineData(LaunchTargetKind.ShellItem, "shell:AppsFolder\\../Other")]
    [InlineData(LaunchTargetKind.ShellItem, "shell:AppsFolder\\Fixture.Application!Main\\Other")]
    [InlineData(LaunchTargetKind.Shortcut, "shell:AppsFolder\\Fixture.Application!Main")]
    [InlineData(LaunchTargetKind.ShellItem, "shell:DocumentsLibrary")]
    public void UnrecognizedEntrancesNeverReachNativeActivation(LaunchTargetKind kind, string value)
    {
        var native = new NativeFixture();
        Assert.Throws<ArgumentException>(() => new WindowsRegisteredApplications(native).Launch(new(kind, value)));
        Assert.Equal(0, native.Activations);
    }

    [Theory]
    [InlineData(true, null)]
    [InlineData(false, "C:\\Example")]
    public void UnsupportedElevationOrWorkingDirectoryNeverSilentlyChangesTheLaunch(bool administrator, string? directory)
    {
        var native = new NativeFixture();
        var target = RegisteredApplicationIdentity.CreateTarget(AppId) with
        { RunAsAdministrator = administrator, WorkingDirectory = directory };
        Assert.Throws<InvalidOperationException>(() => new WindowsRegisteredApplications(native).Launch(target));
        Assert.Equal(0, native.Activations);
    }

    [Fact]
    public void EmbeddedNullArgumentsCannotBeTruncatedByNativeMarshalling()
    {
        var native = new NativeFixture();
        var target = RegisteredApplicationIdentity.CreateTarget(AppId) with { Arguments = "before\0after" };
        Assert.Throws<ArgumentException>(() => new WindowsRegisteredApplications(native).Launch(target));
        Assert.Equal(0, native.Activations);
    }

    [Fact]
    public void NativeActivationFailuresReachTheGuardedLaunchErrorFlow()
    {
        var native = new NativeFixture { ActivationFailure = new COMException("Fixture activation failure") };
        Assert.Throws<COMException>(() => new WindowsRegisteredApplications(native).Launch(RegisteredApplicationIdentity.CreateTarget(AppId)));
        Assert.Equal(1, native.Activations);
    }

    [Fact]
    public void IconBytesRemainIndependentFromTheDiscoveryAndActivationPaths()
    {
        var bytes = new byte[] { 137, 80, 78, 71 };
        var native = new NativeFixture { IconBytes = bytes };
        Assert.Same(bytes, new WindowsRegisteredApplications(native).GetIcon(AppId));
        Assert.Equal(AppId, native.LastAppId); Assert.Equal(1, native.IconReads);
        Assert.Equal(0, native.Reads); Assert.Equal(0, native.Activations);
    }

    [Fact]
    public void MissingIconsFallBackWithoutHidingTheRegisteredApplication()
    {
        var native = new NativeFixture { IconFailure = new COMException("Fixture missing icon"), Entries = [new(AppId, "Fixture")] };
        var service = new WindowsRegisteredApplications(native);
        Assert.Null(service.GetIcon(AppId)); Assert.Single(service.Read()); Assert.Equal(0, native.Activations);
    }

    [Fact]
    public void InvalidIconIdentifiersDoNotBindArbitraryShellItems()
    {
        var native = new NativeFixture();
        Assert.Null(new WindowsRegisteredApplications(native).GetIcon("shell:DocumentsLibrary"));
        Assert.Equal(0, native.IconReads);
    }

    [Fact]
    public async Task NativeBitmapEncodingPreservesStraightRgbAndAlphaWithoutBrighteningTranslucentEdges()
    {
        using var worker = new ShellStaWorker();
        var bytes = await worker.RunAsync(() =>
        {
            var info = new TestBitmapInfo { Header = new()
                { Size = 40, Width = 2, Height = -2, Planes = 1, BitCount = 32 } };
            var bitmap = CreateDIBSection(0, ref info, 0, out var pixels, 0, 0);
            Assert.NotEqual(0, bitmap); Assert.NotEqual(0, pixels);
            try
            {
                Marshal.Copy(new byte[] { 20, 40, 128, 128, 0, 0, 0, 0, 30, 60, 90, 255, 100, 120, 140, 200 }, 0, pixels, 16);
                var nativeType = typeof(WindowsRegisteredApplications).Assembly.GetType(
                    "NebulaLauncher.Infrastructure.Windows.Shell.WindowsRegisteredApplicationsNative", true)!;
                var encoder = nativeType.GetMethod("EncodeBitmap", BindingFlags.NonPublic | BindingFlags.Static)!;
                return Assert.IsType<byte[]>(encoder.Invoke(null, [bitmap]));
            }
            finally { _ = DeleteObject(bitmap); }
        });
        using var stream = new MemoryStream(bytes);
        var frame = BitmapFrame.Create(stream, BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
        var bgra = new FormatConvertedBitmap(frame, PixelFormats.Bgra32, null, 0);
        var actual = new byte[16]; bgra.CopyPixels(actual, 8, 0);
        Assert.Equal(new byte[] { 20, 40, 128, 128 }, actual[..4]);
        Assert.Equal(0, actual[7]);
        Assert.Equal(new byte[] { 30, 60, 90, 255 }, actual[8..12]);
        Assert.Equal(new byte[] { 100, 120, 140, 200 }, actual[12..]);
    }

    [StructLayout(LayoutKind.Sequential)] private struct TestBitmapHeader
    {
        public uint Size; public int Width, Height; public ushort Planes, BitCount;
        public uint Compression, SizeImage; public int X, Y; public uint Used, Important;
    }
    [StructLayout(LayoutKind.Sequential)] private struct TestBitmapInfo
    { public TestBitmapHeader Header; public uint Colors; }
    [DllImport("gdi32.dll")]
    private static extern nint CreateDIBSection(nint dc, ref TestBitmapInfo info, uint usage, out nint pixels, nint section, uint offset);
    [DllImport("gdi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)] private static extern bool DeleteObject(nint value);

    private sealed class NativeFixture : IWindowsRegisteredApplicationsNative
    {
        public IReadOnlyList<RegisteredApplicationInfo> Entries { get; init; } = [];
        public Action? AfterRead { get; init; }
        public Exception? ReadFailure { get; init; }
        public Exception? ActivationFailure { get; init; }
        public Exception? IconFailure { get; init; }
        public byte[]? IconBytes { get; init; }
        public int Reads { get; private set; }
        public int Activations { get; private set; }
        public int IconReads { get; private set; }
        public string? LastAppId { get; private set; }
        public string? LastArguments { get; private set; }
        public IReadOnlyList<RegisteredApplicationInfo> Read(CancellationToken cancellationToken)
        { Reads++; if (ReadFailure is not null) throw ReadFailure; AfterRead?.Invoke(); return Entries; }
        public void Activate(string appId, string? arguments)
        {
            Activations++; LastAppId = appId; LastArguments = arguments;
            if (ActivationFailure is not null) throw ActivationFailure;
        }
        public byte[]? GetIcon(string appId)
        { IconReads++; LastAppId = appId; if (IconFailure is not null) throw IconFailure; return IconBytes; }
    }
}

using System.Runtime.InteropServices;
using NebulaLauncher.Application.Widgets;
using NebulaLauncher.Infrastructure.Windows.Widgets;

namespace NebulaLauncher.Tests;

public sealed class WidgetDesktopNativeRegionTests
{
    [Fact]
    public void ActualOwnedHiddenWindowRegionPreservesCutCornersAndExcludesScreenIconRectangles()
    {
        using var window = new HiddenWindow();
        var native = new WidgetDesktopNative();
        native.SetInputRegion(window.Handle, new(-1920, -200, 360, 190, 14),
            [new(-1900, -180, -1860, -140), new(-1940, -220, -1910, -190)]);
        using var region = window.ReadRegion();
        Assert.False(region.Contains(0, 0));
        Assert.False(region.Contains(5, 5));
        Assert.False(region.Contains(8, 8)); // Partly overlapping icon, clipped to the window's local edge.
        Assert.True(region.Contains(12, 12));
        Assert.False(region.Contains(30, 30));
        Assert.True(region.Contains(80, 30));
        Assert.True(region.Contains(359, 0));
        Assert.True(region.Contains(0, 189));
        Assert.False(region.Contains(359, 189));
        Assert.False(region.Contains(360, 80));
        native.SetInputRegion(window.Handle, null, []);
        using var empty = window.ReadRegion();
        Assert.False(empty.Contains(80, 30));
        Assert.False(window.Visible); // Never shown or attached to Explorer.
    }

    [Fact]
    public void ActualOwnedHiddenWindowRegionClipsExtremePhysicalCoordinatesWithoutOverflow()
    {
        using var window = new HiddenWindow(); var native = new WidgetDesktopNative();
        var bounds = new WidgetDesktopBounds(int.MinValue + 20, int.MaxValue - 200, 100, 100, 0);
        native.SetInputRegion(window.Handle, bounds,
            [new(int.MaxValue - 20, int.MinValue, int.MaxValue, int.MinValue + 100),
             new(bounds.X + 5, bounds.Y + 5, bounds.X + 25, bounds.Y + 25)]);
        using var region = window.ReadRegion();
        Assert.True(region.Contains(0, 0));
        Assert.False(region.Contains(10, 10));
        Assert.True(region.Contains(30, 30));
        Assert.False(window.Visible);
    }

    private sealed class HiddenWindow : IDisposable
    {
        public nint Handle { get; } = CreateWindowEx(0, "STATIC", "", 0x80000000, -32000, -32000, 400, 300, 0, 0, 0, 0);
        public HiddenWindow() => Assert.NotEqual(0, Handle);
        public bool Visible => IsWindowVisible(Handle);
        public OwnedRegion ReadRegion()
        {
            var region = new OwnedRegion(); Assert.NotEqual(0, GetWindowRgn(Handle, region.Handle)); return region;
        }
        public void Dispose() => Assert.True(DestroyWindow(Handle));
    }
    private sealed class OwnedRegion : IDisposable
    {
        public nint Handle { get; } = CreateRectRgn(0, 0, 0, 0);
        public OwnedRegion() => Assert.NotEqual(0, Handle);
        public bool Contains(int x, int y) => PtInRegion(Handle, x, y);
        public void Dispose() => Assert.True(DeleteObject(Handle));
    }
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern nint CreateWindowEx(uint extended, string name, string title, uint style, int x, int y, int width, int height, nint parent, nint menu, nint instance, nint parameter);
    [DllImport("user32.dll")] private static extern bool DestroyWindow(nint window);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(nint window);
    [DllImport("user32.dll")] private static extern int GetWindowRgn(nint window, nint region);
    [DllImport("gdi32.dll")] private static extern nint CreateRectRgn(int left, int top, int right, int bottom);
    [DllImport("gdi32.dll")] private static extern bool PtInRegion(nint region, int x, int y);
    [DllImport("gdi32.dll")] private static extern bool DeleteObject(nint region);
}

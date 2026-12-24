using System.Runtime.InteropServices;
using NebulaLauncher.Application.Contracts;

namespace NebulaLauncher.Infrastructure.Windows.Interop;

public sealed class WindowsPointerController : IPointerController
{
    public bool MoveTo(int physicalX, int physicalY) => SetCursorPos(physicalX, physicalY);

    public static (int X, int Y)? ReadPosition() => GetCursorPos(out var point) ? (point.X, point.Y) : null;

    [StructLayout(LayoutKind.Sequential)] private struct NativePoint { public int X, Y; }
    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetCursorPos(out NativePoint point);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetCursorPos(int x, int y);
}

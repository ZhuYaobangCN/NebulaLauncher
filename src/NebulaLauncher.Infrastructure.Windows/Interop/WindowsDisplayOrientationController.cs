using System.Runtime.InteropServices;
using NebulaLauncher.Application.Contracts;
using NebulaLauncher.Core.Models;

namespace NebulaLauncher.Infrastructure.Windows.Interop;

public sealed class WindowsDisplayOrientationController : IDisplayOrientationController
{
    private const uint OrientationField = 0x80;
    private const uint WidthField = 0x80000, HeightField = 0x100000;

    public DisplayOrientation GetAtPointer()
    {
        if (!GetCursorPos(out var point)) throw new InvalidOperationException("无法读取鼠标位置。");
        var monitor = MonitorFromPoint(point, 2);
        var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>(), DeviceName = "" };
        if (monitor == 0 || !GetMonitorInfoW(monitor, ref info)) throw new InvalidOperationException("未找到鼠标所在屏幕。");
        return Read(info.DeviceName);
    }

    public DisplayOrientation Read(string deviceName) => ReadMode(deviceName).State;

    private static (DisplayOrientation State, DeviceMode Mode) ReadMode(string deviceName)
    {
        var identity = ReadIdentity(deviceName);
        var mode = new DeviceMode { Size = (ushort)Marshal.SizeOf<DeviceMode>(), DeviceName = "", FormName = "" };
        if (!EnumDisplaySettingsExW(deviceName, -1, ref mode, 0)) throw new InvalidOperationException("无法读取屏幕当前设置。");
        if ((mode.Fields & OrientationField) == 0 || mode.DisplayOrientation > 3)
            throw new InvalidOperationException("当前显示驱动没有提供屏幕旋转能力。");
        return (new(deviceName, identity, mode.DisplayOrientation), mode);
    }

    private static DisplayDevice NewDisplayDevice() => new()
    { Size = Marshal.SizeOf<DisplayDevice>(), DeviceName = "", DeviceString = "", DeviceId = "", DeviceKey = "" };

    private static string ReadIdentity(string deviceName)
    {
        var display = NewDisplayDevice();
        if (EnumDisplayDevicesW(deviceName, 0, ref display, 1) && !string.IsNullOrEmpty(display.DeviceId))
            return "monitor:" + display.DeviceId;
        // Some drivers expose an active desktop adapter without child monitor interfaces.
        // Retain its adapter identity instead of rejecting a working output; this cannot identify a same-port monitor swap.
        for (uint index = 0; index < 64; index++)
        {
            display = NewDisplayDevice();
            if (!EnumDisplayDevicesW(null, index, ref display, 0)) break;
            if (display.DeviceName == deviceName && (display.StateFlags & 1) != 0 && !string.IsNullOrEmpty(display.DeviceId))
                return "adapter:" + display.DeviceId + "|" + display.DeviceKey;
        }
        throw new InvalidOperationException("屏幕已断开或无法识别其连接。");
    }

    public void Apply(DisplayOrientation expected, uint quarterTurns)
    {
        var mode = Prepare(expected, quarterTurns);
        var result = ChangeDisplaySettingsExW(expected.DeviceName, ref mode, 0, 2, 0); // CDS_TEST: no display changes.
        if (result != 0) throw new InvalidOperationException(DescribeResult(result));
        // A hotplug or another rotation between the query and preflight must not be overwritten.
        mode = Prepare(expected, quarterTurns);
        result = ChangeDisplaySettingsExW(expected.DeviceName, ref mode, 0, 0, 0); // Dynamic only; never write the registry.
        if (result != 0) throw new InvalidOperationException(DescribeResult(result));
    }

    public bool CanApply(DisplayOrientation expected, uint quarterTurns, out string? error)
    {
        try
        {
            var mode = Prepare(expected, quarterTurns);
            var result = ChangeDisplaySettingsExW(expected.DeviceName, ref mode, 0, 2, 0);
            error = result == 0 ? null : DescribeResult(result);
            return result == 0;
        }
        catch (InvalidOperationException exception) { error = exception.Message; return false; }
    }

    private static DeviceMode Prepare(DisplayOrientation expected, uint quarterTurns)
    {
        if (quarterTurns > 3) throw new ArgumentOutOfRangeException(nameof(quarterTurns));
        var (state, mode) = ReadMode(expected.DeviceName);
        if (state != expected) throw new InvalidOperationException("屏幕连接或方向已变化，请重试。");
        if (mode.DisplayOrientation % 2 != quarterTurns % 2)
            (mode.PelsWidth, mode.PelsHeight) = (mode.PelsHeight, mode.PelsWidth);
        mode.DisplayOrientation = quarterTurns;
        mode.Fields |= OrientationField | WidthField | HeightField;
        return mode;
    }

    private static string DescribeResult(int result) => result switch
    {
        -2 => "显示驱动不支持此旋转模式。",
        -1 => "显示驱动未能切换屏幕方向。",
        1 => "此模式需要重启，未应用临时翻转。",
        _ => $"Windows 拒绝切换屏幕方向（代码 {result}）。"
    };

    [StructLayout(LayoutKind.Sequential)]
    private struct NativePoint { public int X, Y; }
    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct MonitorInfo
    {
        public int Size;
        public NativeRect Monitor, Work;
        public uint Flags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string DeviceName;
    }
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DisplayDevice
    {
        public int Size;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string DeviceName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string DeviceString;
        public uint StateFlags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string DeviceId;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string DeviceKey;
    }
    // DEVMODEW display union (POINTL + orientation + fixed output), 220 bytes in both x86 and x64.
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DeviceMode
    {
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string DeviceName;
        public ushort SpecVersion, DriverVersion, Size, DriverExtra;
        public uint Fields;
        public int PositionX, PositionY;
        public uint DisplayOrientation, DisplayFixedOutput;
        public short Color, Duplex, YResolution, TTOption, Collate;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string FormName;
        public ushort LogPixels;
        public uint BitsPerPel, PelsWidth, PelsHeight, DisplayFlags, DisplayFrequency;
        public uint ICMMethod, ICMIntent, MediaType, DitherType, Reserved1, Reserved2, PanningWidth, PanningHeight;
    }

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetCursorPos(out NativePoint point);
    [DllImport("user32.dll")]
    private static extern nint MonitorFromPoint(NativePoint point, uint flags);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetMonitorInfoW(nint monitor, ref MonitorInfo info);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EnumDisplayDevicesW(string? deviceName, uint index, ref DisplayDevice device, uint flags);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EnumDisplaySettingsExW(string deviceName, int modeNumber, ref DeviceMode mode, uint flags);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int ChangeDisplaySettingsExW(string deviceName, ref DeviceMode mode, nint hwnd, uint flags, nint parameter);
}

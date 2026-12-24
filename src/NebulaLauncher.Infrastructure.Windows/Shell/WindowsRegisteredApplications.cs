using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using NebulaLauncher.Application.Catalog;
using NebulaLauncher.Core.Models;

namespace NebulaLauncher.Infrastructure.Windows.Shell;

public sealed record RegisteredApplicationInfo(string AppId, string Name);

/// <summary>Native boundary; fixtures can enumerate, activate and supply icons without touching user applications.</summary>
public interface IWindowsRegisteredApplicationsNative
{
    IReadOnlyList<RegisteredApplicationInfo> Read(CancellationToken cancellationToken);
    void Activate(string appId, string? arguments);
    byte[]? GetIcon(string appId);
}

/// <summary>Native methods require an STA thread. Metadata and icons use the Shell worker; activation can use the UI STA.</summary>
public sealed class WindowsRegisteredApplications(IWindowsRegisteredApplicationsNative? native = null)
{
    private readonly IWindowsRegisteredApplicationsNative _native = native ?? new WindowsRegisteredApplicationsNative();

    public IReadOnlyList<RegisteredApplicationInfo> Read(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var result = new Dictionary<string, RegisteredApplicationInfo>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in _native.Read(cancellationToken))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!RegisteredApplicationIdentity.IsValidAppId(entry.AppId) || string.IsNullOrWhiteSpace(entry.Name)) continue;
            result.TryAdd(entry.AppId, entry with { Name = entry.Name.Trim() });
        }
        cancellationToken.ThrowIfCancellationRequested();
        return result.Values.OrderBy(entry => entry.Name, StringComparer.OrdinalIgnoreCase)
            .ThenBy(entry => entry.AppId, StringComparer.Ordinal).ToArray();
    }

    public void Launch(LaunchTarget target)
    {
        if (!RegisteredApplicationIdentity.TryGetAppId(target, out var appId))
            throw new ArgumentException("Windows 注册应用入口无效。", nameof(target));
        if (target.RunAsAdministrator || !string.IsNullOrWhiteSpace(target.WorkingDirectory))
            throw new InvalidOperationException("Windows 注册应用不支持管理员启动或自定义工作目录，请清除这两项设置。");
        if (target.Arguments is { Length: > 32767 } || target.Arguments?.Contains('\0') == true)
            throw new ArgumentException("应用启动参数无效。", nameof(target));
        _native.Activate(appId, target.Arguments);
    }

    public byte[]? GetIcon(string appId)
    {
        if (!RegisteredApplicationIdentity.IsValidAppId(appId)) return null;
        try { return _native.GetIcon(appId); }
        catch (Exception exception) when (exception is COMException or IOException or UnauthorizedAccessException or
            ArgumentException or InvalidOperationException or NotSupportedException or FormatException) { return null; }
    }

    /// <summary>Reads a link's AppUserModelID or AppsFolder PIDL without resolving, repairing or executing the link.</summary>
    public static string? ReadShortcutAppId(string path)
    {
        if (!Path.GetExtension(path).Equals(".lnk", StringComparison.OrdinalIgnoreCase)) return null;
        try
        {
            var explicitId = WindowsTaskbarEntryStore.ReadApplicationId(path);
            if (RegisteredApplicationIdentity.IsValidAppId(explicitId)) return explicitId;
            return WindowsRegisteredApplicationsNative.ReadShortcutTargetAppId(path);
        }
        catch (Exception exception) when (exception is COMException or IOException or UnauthorizedAccessException or
            ArgumentException or InvalidOperationException or NotSupportedException) { return null; }
    }
}

internal sealed class WindowsRegisteredApplicationsNative : IWindowsRegisteredApplicationsNative
{
    public IReadOnlyList<RegisteredApplicationInfo> Read(CancellationToken cancellationToken)
    {
        object? shellObject = null;
        object? folderObject = null;
        object? itemsObject = null;
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            var shellType = Type.GetTypeFromProgID("Shell.Application", true)!;
            shellObject = Activator.CreateInstance(shellType) ?? throw new InvalidOperationException("无法读取 Windows 注册应用。");
            dynamic shell = shellObject;
            folderObject = shell.NameSpace("shell:::{4234d49b-0245-4df3-b780-3893943456e1}");
            if (folderObject is null) throw new InvalidOperationException("Windows 应用目录暂不可用。");
            dynamic folder = folderObject;
            itemsObject = folder.Items();
            if (itemsObject is null) throw new InvalidOperationException("无法枚举 Windows 应用目录。");
            dynamic items = itemsObject;
            int count = items.Count;
            if (count is < 0 or > 100000) throw new InvalidOperationException("Windows 应用目录返回了无效的项目数量。");
            var result = new List<RegisteredApplicationInfo>();
            for (var index = 0; index < count; index++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                object? itemObject = null;
                try
                {
                    itemObject = items.Item(index);
                    if (itemObject is null) throw new InvalidOperationException("Windows 应用目录在扫描中发生变化，请刷新重试。");
                    dynamic item = itemObject;
                    string? appId = item.Path as string;
                    if (!RegisteredApplicationIdentity.IsValidAppId(appId)) continue;
                    string? name = item.Name as string;
                    if (string.IsNullOrWhiteSpace(name)) continue;
                    result.Add(new(appId!, name));
                }
                finally { Release(itemObject); }
            }
            cancellationToken.ThrowIfCancellationRequested();
            return result;
        }
        finally { Release(itemsObject); Release(folderObject); Release(shellObject); }
    }

    public void Activate(string appId, string? arguments)
    {
        var manager = (IApplicationActivationManager)new ApplicationActivationManager();
        try
        {
            // AO_NOERRORUI keeps failures in the launcher's existing guarded error flow.
            Marshal.ThrowExceptionForHR(manager.ActivateApplication(appId, arguments, 2, out _));
        }
        finally { Release(manager); }
    }

    public byte[]? GetIcon(string appId)
    {
        // Some Shell registrations supply only a smaller icon resource.
        try { var preferred = ReadIcon(appId, 64); if (preferred is not null) return preferred; }
        catch (COMException) { }
        return ReadIcon(appId, 32);
    }

    private static byte[]? ReadIcon(string appId, int size)
    {
        IShellItemImageFactory? factory = null;
        nint bitmap = 0;
        try
        {
            var interfaceId = typeof(IShellItemImageFactory).GUID;
            Marshal.ThrowExceptionForHR(SHCreateItemFromParsingName(RegisteredApplicationIdentity.Prefix + appId,
                0, in interfaceId, out factory));
            // SIIGBF_ICONONLY | SIIGBF_BIGGERSIZEOK; never load app content or force a low-resolution icon upward.
            Marshal.ThrowExceptionForHR(factory.GetImage(new NativeSize(size, size), 0x5, out bitmap));
            if (bitmap == 0) return null;
            return EncodeBitmap(bitmap);
        }
        finally { if (bitmap != 0) _ = DeleteObject(bitmap); Release(factory); }
    }

    internal static string? ReadShortcutTargetAppId(string path)
    {
        object? linkObject = null;
        IPropertyStore? store = null;
        nint idList = 0;
        var value = new PropertyVariant();
        try
        {
            linkObject = new ShellLink();
            ((IPersistFile)linkObject).Load(path, 0);
            ((IShellLinkW)linkObject).GetIDList(out idList);
            if (idList == 0) return null;
            var interfaceId = typeof(IPropertyStore).GUID;
            Marshal.ThrowExceptionForHR(SHGetPropertyStoreFromIDList(idList, 0, in interfaceId, out store));
            var key = new PropertyKey(new("9f4c2855-9f79-4b39-a8d0-e1d42de1d5f3"), 5);
            Marshal.ThrowExceptionForHR(store.GetValue(in key, out value));
            var appId = value.Type == 31 ? Marshal.PtrToStringUni(value.Pointer) : null;
            return RegisteredApplicationIdentity.IsValidAppId(appId) ? appId : null;
        }
        finally
        {
            _ = PropVariantClear(ref value);
            if (idList != 0) Marshal.FreeCoTaskMem(idList);
            Release(store); Release(linkObject);
        }
    }

    private static byte[]? EncodeBitmap(nint bitmap)
    {
        if (GetObject(bitmap, Marshal.SizeOf<NativeBitmap>(), out var description) == 0) return null;
        var width = description.Width;
        var height = Math.Abs(description.Height);
        if (width is <= 0 or > 512 || height is <= 0 or > 512) return null;
        var pixels = new byte[width * height * 4];
        var info = new BitmapInfo
        {
            Header = new BitmapInfoHeader
            {
                Size = (uint)Marshal.SizeOf<BitmapInfoHeader>(), Width = width, Height = -height,
                Planes = 1, BitCount = 32, SizeImage = (uint)pixels.Length
            }
        };
        var dc = GetDC(0);
        if (dc == 0) return null;
        try { if (GetDIBits(dc, bitmap, 0, (uint)height, pixels, ref info, 0) != height) return null; }
        finally { _ = ReleaseDC(0, dc); }
        // Legacy opaque GDI icons can have an unused, all-zero alpha channel.
        var hasAlpha = false;
        for (var index = 3; index < pixels.Length; index += 4) hasAlpha |= pixels[index] != 0;
        if (!hasAlpha) for (var index = 3; index < pixels.Length; index += 4) pixels[index] = 255;
        // Preserve the Shell icon's straight BGRA values; Pbgra32 would brighten translucent pixels on PNG encoding.
        var source = BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgra32, null, pixels, width * 4);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(source));
        using var buffer = new MemoryStream();
        encoder.Save(buffer);
        return buffer.ToArray();
    }

    private static void Release(object? value)
    {
        if (value is not null && Marshal.IsComObject(value)) Marshal.FinalReleaseComObject(value);
    }

    [ComImport, Guid("45BA127D-10A8-46EA-8AB7-56EA9078943C")] private class ApplicationActivationManager { }
    [ComImport, Guid("2e941141-7f97-4756-ba1d-9decde894a3d"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IApplicationActivationManager
    {
        [PreserveSig] int ActivateApplication([MarshalAs(UnmanagedType.LPWStr)] string appId,
            [MarshalAs(UnmanagedType.LPWStr)] string? arguments, uint options, out uint processId);
    }

    [ComImport, Guid("bcc18b79-ba16-442f-80c4-8a59c30c463b"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellItemImageFactory
    {
        [PreserveSig] int GetImage(NativeSize size, uint flags, out nint bitmap);
    }
    [StructLayout(LayoutKind.Sequential)] private readonly struct NativeSize(int width, int height)
    { public readonly int Width = width; public readonly int Height = height; }
    [StructLayout(LayoutKind.Sequential)] private struct NativeBitmap
    { public int Type, Width, Height, WidthBytes; public ushort Planes, BitsPixel; public nint Bits; }
    [StructLayout(LayoutKind.Sequential)] private struct BitmapInfoHeader
    {
        public uint Size; public int Width, Height; public ushort Planes, BitCount;
        public uint Compression, SizeImage; public int XPelsPerMeter, YPelsPerMeter; public uint ClrUsed, ClrImportant;
    }
    [StructLayout(LayoutKind.Sequential)] private struct BitmapInfo
    { public BitmapInfoHeader Header; public uint Colors; }

    [ComImport, Guid("00021401-0000-0000-C000-000000000046")] private class ShellLink { }
    [ComImport, Guid("000214F9-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellLinkW
    {
        void GetPath(nint path, int count, nint findData, uint flags);
        void GetIDList(out nint idList);
    }
    [StructLayout(LayoutKind.Sequential)] private readonly struct PropertyKey(Guid formatId, uint propertyId)
    { public readonly Guid FormatId = formatId; public readonly uint PropertyId = propertyId; }
    [StructLayout(LayoutKind.Explicit, Size = 24)] private struct PropertyVariant
    { [FieldOffset(0)] public ushort Type; [FieldOffset(8)] public nint Pointer; }
    [ComImport, Guid("886d8eeb-8cf2-4446-8d02-cdba1dbdcf99"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IPropertyStore
    {
        [PreserveSig] int GetCount(out uint count);
        [PreserveSig] int GetAt(uint index, out PropertyKey key);
        [PreserveSig] int GetValue(in PropertyKey key, out PropertyVariant value);
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, PreserveSig = true)]
    private static extern int SHCreateItemFromParsingName(string path, nint bindContext, in Guid interfaceId,
        out IShellItemImageFactory factory);
    [DllImport("shell32.dll", PreserveSig = true)]
    private static extern int SHGetPropertyStoreFromIDList(nint idList, uint flags, in Guid interfaceId, out IPropertyStore store);
    [DllImport("ole32.dll")] private static extern int PropVariantClear(ref PropertyVariant value);
    [DllImport("gdi32.dll", EntryPoint = "GetObjectW")]
    private static extern int GetObject(nint bitmap, int size, out NativeBitmap description);
    [DllImport("gdi32.dll")]
    private static extern int GetDIBits(nint dc, nint bitmap, uint start, uint count, [Out] byte[] pixels, ref BitmapInfo info, uint usage);
    [DllImport("gdi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)] private static extern bool DeleteObject(nint value);
    [DllImport("user32.dll")] private static extern nint GetDC(nint window);
    [DllImport("user32.dll")] private static extern int ReleaseDC(nint window, nint dc);
}

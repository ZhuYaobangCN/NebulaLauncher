using System.Runtime.InteropServices;

namespace NebulaLauncher.Infrastructure.Windows.Widgets;

/// <summary>Displays the borrowed layered HWND's live bitmap without creating a Direct3D device or copying pixels.</summary>
internal sealed class WidgetDesktopComposition : IWidgetDesktopComposition
{
    private nint _device, _target, _visual, _surface;

    internal WidgetDesktopComposition(nint companion, nint source)
    {
        try
        {
            var id = new Guid("C37EA93A-E7AA-450D-B16F-9746CB0407F3");
            Marshal.ThrowExceptionForHR(DCompositionCreateDevice2(0, ref id, out _device));
            Marshal.ThrowExceptionForHR(Call<CreateTarget>(_device, 6)(_device, companion, 1, out _target));
            Marshal.ThrowExceptionForHR(Call<CreateObject>(_device, 7)(_device, out _visual));
            Marshal.ThrowExceptionForHR(Call<CreateSurface>(_device, 11)(_device, source, out _surface));
            Marshal.ThrowExceptionForHR(Call<SetObject>(_visual, 15)(_visual, _surface));
            Marshal.ThrowExceptionForHR(Call<SetObject>(_target, 3)(_target, _visual));
            Marshal.ThrowExceptionForHR(Call<Invoke>(_device, 3)(_device));
        }
        catch (COMException error)
        { Dispose(); throw new InvalidOperationException("无法创建桌面组件的显示图层。", error); }
        catch { Dispose(); throw; }
    }

    public bool IsAlive
    {
        get
        {
            if (_device == 0) return false;
            var result = Call<CheckState>(_device, 26)(_device, out var valid);
            return result >= 0 && valid != 0;
        }
    }

    public void Dispose()
    {
        if (_target != 0) _ = Call<SetObject>(_target, 3)(_target, 0);
        if (_device != 0) _ = Call<Invoke>(_device, 3)(_device);
        Release(ref _surface); Release(ref _visual); Release(ref _target); Release(ref _device);
    }
    private static T Call<T>(nint instance, int slot) where T : Delegate =>
        Marshal.GetDelegateForFunctionPointer<T>(Marshal.ReadIntPtr(Marshal.ReadIntPtr(instance), slot * IntPtr.Size));
    private static void Release(ref nint instance)
    { if (instance == 0) return; _ = Call<ReleaseObject>(instance, 2)(instance); instance = 0; }

    [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int Invoke(nint self);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int CreateTarget(nint self, nint window, int topmost, out nint target);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int CreateObject(nint self, out nint created);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int CreateSurface(nint self, nint source, out nint surface);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int SetObject(nint self, nint value);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int CheckState(nint self, out int valid);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate uint ReleaseObject(nint self);
    [DllImport("dcomp.dll")] private static extern int DCompositionCreateDevice2(nint renderingDevice, ref Guid iid, out nint device);
}

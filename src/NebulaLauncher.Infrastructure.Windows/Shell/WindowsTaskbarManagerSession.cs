using System.Runtime.InteropServices;

namespace NebulaLauncher.Infrastructure.Windows.Shell;

/// <summary>WinRT ABI for Windows.UI.Shell.TaskbarManager. Creation never requests a pin.</summary>
internal sealed class WindowsTaskbarManagerSession : ITaskbarManagerSession
{
    private readonly nint _manager;
    private readonly bool _initialized;
    private readonly int _threadId = Environment.CurrentManagedThreadId;
    private bool _disposed;

    private WindowsTaskbarManagerSession(nint manager, bool initialized)
    {
        _manager = manager;
        _initialized = initialized;
    }

    public static ITaskbarManagerSession? TryCreate()
    {
        // Async continuations must stay in the foreground window's STA. No WPF dependency is needed.
        if (Thread.CurrentThread.GetApartmentState() != ApartmentState.STA || SynchronizationContext.Current is null)
            return null;
        nint className = 0, marker = 0, factory = 0, manager = 0;
        var initialized = false;
        try
        {
            Marshal.ThrowExceptionForHR(RoInitialize(0)); initialized = true;
            const string name = "Windows.UI.Shell.TaskbarManager";
            Marshal.ThrowExceptionForHR(WindowsCreateString(name, (uint)name.Length, out className));
            // Acquiring this marker enables unpackaged-desktop support. Old OS versions lack it.
            var markerId = new Guid("cdfefd63-e879-4134-b9a7-8283f05f9480");
            var result = RoGetActivationFactory(className, in markerId, out marker);
            if (result < 0) return null;
            var factoryId = new Guid("db32ab74-de52-4fe6-b7b6-95ff9f8395df");
            Marshal.ThrowExceptionForHR(RoGetActivationFactory(className, in factoryId, out factory));
            Marshal.ThrowExceptionForHR(Method<GetObject>(factory, 6)(factory, out manager));
            var session = new WindowsTaskbarManagerSession(manager, initialized);
            manager = 0; initialized = false;
            return session;
        }
        finally
        {
            if (manager != 0) Marshal.Release(manager);
            if (factory != 0) Marshal.Release(factory);
            if (marker != 0) Marshal.Release(marker);
            if (className != 0) _ = WindowsDeleteString(className);
            if (initialized) RoUninitialize();
        }
    }

    public bool IsSupported => ReadBoolean(6);
    public bool IsPinningAllowed => ReadBoolean(7);
    public async Task<bool> IsCurrentAppPinnedAsync(CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(3));
        try { return await RunBooleanOperationAsync(8, timeout.Token); }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        { throw new TimeoutException("Windows 未及时返回任务栏状态。"); }
    }
    public Task<bool> RequestPinCurrentAppAsync(CancellationToken cancellationToken) => RunBooleanOperationAsync(10, cancellationToken);

    private bool ReadBoolean(int slot)
    {
        VerifyThread();
        Marshal.ThrowExceptionForHR(Method<GetBoolean>(_manager, slot)(_manager, out var value));
        return value != 0;
    }

    private async Task<bool> RunBooleanOperationAsync(int slot, CancellationToken cancellationToken)
    {
        VerifyThread(); cancellationToken.ThrowIfCancellationRequested();
        Marshal.ThrowExceptionForHR(Method<GetObject>(_manager, slot)(_manager, out var operation));
        nint info = 0;
        try
        {
            var infoId = new Guid("00000036-0000-0000-c000-000000000046");
            Marshal.ThrowExceptionForHR(Marshal.QueryInterface(operation, in infoId, out info));
            while (true)
            {
                VerifyThread(); cancellationToken.ThrowIfCancellationRequested();
                Marshal.ThrowExceptionForHR(Method<GetInt32>(info, 7)(info, out var status));
                if (status == 1)
                {
                    Marshal.ThrowExceptionForHR(Method<GetBoolean>(operation, 8)(operation, out var value));
                    return value != 0;
                }
                if (status == 2) throw new OperationCanceledException("Windows 已取消固定请求。", cancellationToken);
                if (status == 3)
                {
                    Marshal.ThrowExceptionForHR(Method<GetInt32>(info, 8)(info, out var error));
                    Marshal.ThrowExceptionForHR(error);
                    throw new COMException("Windows 固定请求失败。");
                }
                await Task.Delay(75, cancellationToken);
            }
        }
        catch (OperationCanceledException)
        {
            if (info != 0) _ = Method<Invoke>(info, 9)(info);
            throw;
        }
        finally
        {
            if (info != 0) { _ = Method<Invoke>(info, 10)(info); Marshal.Release(info); }
            Marshal.Release(operation);
        }
    }

    private void VerifyThread()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (Environment.CurrentManagedThreadId != _threadId)
            throw new InvalidOperationException("固定操作必须保持在前台窗口线程。");
    }

    public void Dispose()
    {
        if (_disposed) return;
        VerifyThread(); _disposed = true;
        Marshal.Release(_manager);
        if (_initialized) RoUninitialize();
    }

    private static T Method<T>(nint instance, int slot) where T : Delegate =>
        Marshal.GetDelegateForFunctionPointer<T>(Marshal.ReadIntPtr(Marshal.ReadIntPtr(instance), slot * nint.Size));

    [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int GetObject(nint instance, out nint value);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int GetBoolean(nint instance, out byte value);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int GetInt32(nint instance, out int value);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int Invoke(nint instance);
    [DllImport("combase.dll")] private static extern int RoInitialize(uint type);
    [DllImport("combase.dll")] private static extern void RoUninitialize();
    [DllImport("combase.dll", CharSet = CharSet.Unicode)] private static extern int WindowsCreateString(string value, uint length, out nint hstring);
    [DllImport("combase.dll")] private static extern int WindowsDeleteString(nint hstring);
    [DllImport("combase.dll")] private static extern int RoGetActivationFactory(nint className, in Guid iid, out nint factory);
}

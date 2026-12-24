using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.InteropServices;
using NebulaLauncher.Application.Contracts;
using NebulaLauncher.Core.Models;

namespace NebulaLauncher.Infrastructure.Windows.Interop;

public sealed class WindowsScreenInputGuard : IScreenInputGuard
{
    private readonly ISystemSessionMonitor? _systemSession;
    private readonly IScreenLockDiagnostics? _diagnostics;
    private readonly ConcurrentQueue<GuardDiagnostic> _pendingDiagnostics = new();
    private int _diagnosticDrainScheduled;
    private readonly HookProcedure _keyboardCallback, _mouseCallback;
    private Thread? _thread;
    private ManualResetEventSlim? _ready;
    private nint _keyboard, _mouse;
    private volatile uint _threadId;
    private volatile bool _active, _stop, _draining;
    private string? _startError;
    private ScreenLockInputFilter? _filter;
    private int _faultSignaled;
    private int _generation;
    private long _lastHeartbeat, _releaseStarted;
    private bool _disposed;
    private readonly ScreenLockActivityGate _activityGate = new();
    private HotkeyGesture _unlockGesture = HotkeyGesture.ScreenLock;
    public event Action? UnlockRequested;
    public event Action? ActivityDetected;
    public event Action<string>? Faulted;
    public bool IsReleasing => _draining;

    public WindowsScreenInputGuard(ISystemSessionMonitor? systemSession = null, IScreenLockDiagnostics? diagnostics = null)
    { _systemSession = systemSession; _diagnostics = diagnostics; _keyboardCallback = Keyboard; _mouseCallback = Mouse; }

    public void ConfigureUnlockGesture(HotkeyGesture gesture)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_active || _draining || _thread?.IsAlive == true) throw new InvalidOperationException("输入保护期间不能修改解锁快捷键。");
        ShortcutConfiguration.ValidateGlobalGesture(gesture);
        _unlockGesture = gesture;
    }

    public void Engage()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_systemSession?.State.IsInteractive == false) throw new InvalidOperationException("Windows 会话不可用，不能建立输入保护。");
        if (_active) return;
        if (_thread?.IsAlive == true) throw new InvalidOperationException("输入保护尚未结束，请重试。");
        if (!UnhookInput()) throw new InvalidOperationException("旧输入保护尚未清理，临时锁定暂不可用。");
        Interlocked.Increment(ref _generation);
        _activityGate.Reset();
        _ready?.Dispose(); _ready = new(); _startError = null; _stop = false; _faultSignaled = 0;
        KeepAlive();
        Log("guard.engage-requested");
        _thread = new Thread(Pump) { IsBackground = true, Name = "Nebula lock input" };
        _thread.Start();
        if (!_ready.Wait(TimeSpan.FromSeconds(3)) || !_active)
        { ForceRelease("initialization-failed"); throw new InvalidOperationException(_startError ?? "输入保护初始化超时。"); }
        Log("guard.engaged", success: true);
    }

    public void Release()
    {
        if (_draining) return;
        if (_active && _thread?.IsAlive == true)
        {
            Interlocked.Increment(ref _generation);
            Interlocked.Exchange(ref _releaseStarted, Environment.TickCount64);
            _draining = true; _active = false;
            Log("guard.release-drain-started");
            PostThreadMessage(_threadId, 0x8001, 0, 0);
            return;
        }
        ForceRelease("release-inactive");
    }

    private void ForceRelease(string reason)
    {
        Interlocked.Increment(ref _generation); _active = false; _draining = false; _stop = true;
        var removed = UnhookInput();
        if (_threadId != 0) PostThreadMessage(_threadId, 0x0012, 0, 0);
        if (_thread is { IsAlive: true } && _thread != Thread.CurrentThread) _thread.Join(500);
        Log("guard.force-released", reason, success: removed);
    }

    public void Abort() => ForceRelease("abort");

    private bool UnhookInput()
    {
        var mouse = Unhook(ref _mouse, "mouse");
        var keyboard = Unhook(ref _keyboard, "keyboard");
        return mouse && keyboard;
    }

    private bool Unhook(ref nint field, string reason)
    {
        var handle = Interlocked.Exchange(ref field, 0);
        if (handle == 0) return true;
        var success = UnhookWindowsHookEx(handle);
        var error = success ? (int?)null : Marshal.GetLastWin32Error();
        // Inactive callbacks always pass input through, including if native cleanup failed.
        // Retain ownership for a later cleanup attempt; do not install another hook on top.
        if (!success) Interlocked.CompareExchange(ref field, handle, 0);
        Log("guard.unhook", reason, success, error);
        return success;
    }

    private void Pump()
    {
        nuint timer = 0;
        try
        {
            var sessionVersion = _systemSession?.State.Version;
            if (_systemSession?.State.IsInteractive == false) throw new InvalidOperationException("Windows 会话不可用。");
            _threadId = GetCurrentThreadId();
            PeekMessage(out _, 0, 0, 0, 0); // Create the queue before Release can post WM_QUIT.
            var pressed = Enumerable.Range(1, 254).Where(k => k is not (0x10 or 0x11 or 0x12) && (GetAsyncKeyState(k) & 0x8000) != 0);
            _filter = new(pressed.Select(k => (uint)k), _unlockGesture);
            var module = GetModuleHandle(null);
            _keyboard = SetWindowsHookEx(13, _keyboardCallback, module, 0);
            if (_keyboard == 0) { Log("guard.hook-install", "keyboard", false, Marshal.GetLastWin32Error()); throw new InvalidOperationException("无法保护键盘输入。"); }
            Log("guard.hook-install", "keyboard", true);
            _mouse = SetWindowsHookEx(14, _mouseCallback, module, 0);
            if (_mouse == 0) { Log("guard.hook-install", "mouse", false, Marshal.GetLastWin32Error()); throw new InvalidOperationException("无法保护鼠标输入。"); }
            Log("guard.hook-install", "mouse", true);
            timer = SetTimer(0, 0, 250, 0);
            if (timer == 0) { Log("guard.timer-install", success: false, error: Marshal.GetLastWin32Error()); throw new InvalidOperationException("无法监测输入保护状态。"); }
            _active = !_stop && _systemSession?.State.IsInteractive != false && sessionVersion == _systemSession?.State.Version;
            if (!_active) return;
            _ready!.Set();
            while (!_stop)
            {
                var received = GetMessage(out var message, 0, 0, 0);
                if (received <= 0) { if (!_stop) SignalFault("message-pump-stopped"); break; }
                if (_draining && !_filter.HasBlockedKeys) { Log("guard.release-drain-completed"); break; }
                // Check every message so a busy queue cannot starve the low-priority timer.
                var timeout = ScreenLockInputTimeoutPolicy.Evaluate(Environment.TickCount64,
                    Interlocked.Read(ref _lastHeartbeat), Interlocked.Read(ref _releaseStarted), _active, _draining);
                if (timeout != ScreenLockInputTimeout.None)
                { SignalFault(timeout == ScreenLockInputTimeout.ReleaseDrainExpired ? "release-drain-timeout" : "heartbeat-timeout"); break; }
                TranslateMessage(ref message); DispatchMessage(ref message);
            }
        }
        catch (Exception ex)
        {
            _startError = "无法建立输入保护，已恢复正常输入。";
            Log("guard.thread-failed", ex.GetType().Name, false);
            if (_active || _draining) SignalFault("input-thread-failure");
        }
        finally
        {
            _active = false;
            if (timer != 0) KillTimer(0, timer);
            UnhookInput();
            _filter = null; _activityGate.Reset();
            _threadId = 0; _draining = false; _ready!.Set();
            Log("guard.thread-stopped", success: true);
        }
    }

    private nint Keyboard(int code, nint wParam, nint lParam)
    {
        if (code < 0 || _stop || _systemSession?.State.IsInteractive == false || !_active && !_draining) return CallNextHookEx(0, code, wParam, lParam);
        try
        {
            var message = (uint)wParam;
            if (message is not (0x0100 or 0x0101 or 0x0104 or 0x0105)) return CallNextHookEx(0, code, wParam, lParam);
            var key = (uint)Marshal.ReadInt32(lParam); var down = message is 0x0100 or 0x0104;
            if (_draining)
            {
                var generation = Volatile.Read(ref _generation);
                var suppress = _filter!.SuppressDuringRelease(key, down);
                if (!_filter.HasBlockedKeys) { _stop = true; PostThreadMessage(_threadId, 0x0012, 0, 0); }
                return suppress && _draining && _systemSession?.State.IsInteractive != false && generation == Volatile.Read(ref _generation)
                    ? 1 : CallNextHookEx(0, code, wParam, lParam);
            }
            var lockGeneration = Volatile.Read(ref _generation);
            var result = _filter!.Keyboard(key, down);
            if (result.ReportActivity) SignalActivity();
            if (result.RequestUnlock)
            {
                var generation = Volatile.Read(ref _generation);
                ThreadPool.QueueUserWorkItem(_ =>
                { try { if (_active && generation == Volatile.Read(ref _generation)) UnlockRequested?.Invoke(); } catch (Exception) { SignalFault("unlock-handler-failure"); } });
            }
            return result.Suppress && _active && !_stop && _systemSession?.State.IsInteractive != false && lockGeneration == Volatile.Read(ref _generation)
                ? 1 : CallNextHookEx(0, code, wParam, lParam);
        }
        catch (Exception) { SignalFault("keyboard-callback-failure"); return CallNextHookEx(0, code, wParam, lParam); }
    }

    private nint Mouse(int code, nint wParam, nint lParam)
    {
        if (code < 0 || !_active || _stop || _systemSession?.State.IsInteractive == false) return CallNextHookEx(0, code, wParam, lParam);
        try
        {
            // MSLLHOOKSTRUCT.mouseData follows the two POINT coordinates.
            var button = (uint)Marshal.ReadInt32(lParam, 8) >> 16;
            var generation = Volatile.Read(ref _generation);
            var result = _filter!.Mouse((uint)wParam, button);
            if (result.ReportActivity) SignalActivity();
            return result.Suppress && _active && !_stop && _systemSession?.State.IsInteractive != false && generation == Volatile.Read(ref _generation)
                ? 1 : CallNextHookEx(0, code, wParam, lParam);
        }
        catch (Exception) { SignalFault("mouse-callback-failure"); return CallNextHookEx(0, code, wParam, lParam); }
    }

    private void SignalActivity()
    {
        if (!_active || !_activityGate.TryReport(Environment.TickCount64)) return;
        var generation = Volatile.Read(ref _generation);
        ThreadPool.QueueUserWorkItem(_ =>
        {
            try { if (_active && generation == Volatile.Read(ref _generation)) ActivityDetected?.Invoke(); }
            catch (Exception) { SignalFault("activity-handler-failure"); }
        });
    }

    private void SignalFault(string reason)
    {
        if (Interlocked.Exchange(ref _faultSignaled, 1) != 0) return;
        ForceRelease(reason);
        var generation = Volatile.Read(ref _generation);
        var message = reason == "release-drain-timeout" ? "松键等待超时，已强制恢复正常输入。" : "输入保护中断，已解除临时锁定。";
        ThreadPool.QueueUserWorkItem(_ => { try { if (generation == Volatile.Read(ref _generation)) Faulted?.Invoke(message); } catch (Exception) { } });
    }

    private void Log(string eventName, string? reason = null, bool? success = null, int? error = null)
    {
        if (_diagnostics is null) return;
        var generation = Volatile.Read(ref _generation);
        // Never wait for a writer on a native callback, nor log any actual input value.
        var origin = new ScreenLockDiagnosticOrigin(DateTime.UtcNow, Stopwatch.GetTimestamp(), Environment.CurrentManagedThreadId);
        _pendingDiagnostics.Enqueue(new(eventName, reason, generation, success, error, origin));
        if (Interlocked.CompareExchange(ref _diagnosticDrainScheduled, 1, 0) == 0)
            ThreadPool.QueueUserWorkItem(_ => DrainDiagnostics());
    }

    private void DrainDiagnostics()
    {
        do
        {
            while (_pendingDiagnostics.TryDequeue(out var item))
                _diagnostics.RecordSafely(item.EventName, item.Reason, item.Generation, item.Success, item.Error, item.Origin);
            Interlocked.Exchange(ref _diagnosticDrainScheduled, 0);
        } while (!_pendingDiagnostics.IsEmpty && Interlocked.CompareExchange(ref _diagnosticDrainScheduled, 1, 0) == 0);
    }

    private readonly record struct GuardDiagnostic(string EventName, string? Reason, long Generation, bool? Success, int? Error,
        ScreenLockDiagnosticOrigin Origin);

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true; ForceRelease("dispose");
        if (_thread?.IsAlive != true) { _ready?.Dispose(); _ready = null; }
    }

    public void KeepAlive() => Interlocked.Exchange(ref _lastHeartbeat, Environment.TickCount64);

    private delegate nint HookProcedure(int code, nint wParam, nint lParam);
    [StructLayout(LayoutKind.Sequential)] private struct NativeMessage
    { public nint Window; public uint Message; public nuint WParam; public nint LParam; public uint Time; public int X, Y; public uint Private; }
    [DllImport("user32.dll", EntryPoint = "SetWindowsHookExW", SetLastError = true)]
    private static extern nint SetWindowsHookEx(int hook, HookProcedure callback, nint module, uint thread);
    [DllImport("user32.dll", SetLastError = true)] private static extern bool UnhookWindowsHookEx(nint hook);
    [DllImport("user32.dll")] private static extern nint CallNextHookEx(nint hook, int code, nint wParam, nint lParam);
    [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int key);
    [DllImport("user32.dll", EntryPoint = "GetMessageW")] private static extern int GetMessage(out NativeMessage message, nint window, uint min, uint max);
    [DllImport("user32.dll", EntryPoint = "PeekMessageW")] private static extern bool PeekMessage(out NativeMessage message, nint window, uint min, uint max, uint remove);
    [DllImport("user32.dll")] private static extern bool TranslateMessage(ref NativeMessage message);
    [DllImport("user32.dll", EntryPoint = "DispatchMessageW")] private static extern nint DispatchMessage(ref NativeMessage message);
    [DllImport("user32.dll", EntryPoint = "PostThreadMessageW")] private static extern bool PostThreadMessage(uint thread, uint message, nint wParam, nint lParam);
    [DllImport("user32.dll", SetLastError = true)] private static extern nuint SetTimer(nint window, nuint id, uint interval, nint callback);
    [DllImport("user32.dll")] private static extern bool KillTimer(nint window, nuint id);
    [DllImport("kernel32.dll")] private static extern uint GetCurrentThreadId();
    [DllImport("kernel32.dll", EntryPoint = "GetModuleHandleW", CharSet = CharSet.Unicode)] private static extern nint GetModuleHandle(string? module);
}

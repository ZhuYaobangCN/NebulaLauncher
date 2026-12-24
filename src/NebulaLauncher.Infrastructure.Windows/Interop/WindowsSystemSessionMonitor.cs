using System.Runtime.InteropServices;
using System.Windows.Interop;
using System.Windows.Threading;
using NebulaLauncher.Application.Contracts;
using NebulaLauncher.Core.Models;

namespace NebulaLauncher.Infrastructure.Windows.Interop;

/// <summary>Pure notification state. Desktop readiness cannot erase a system lock or sleep.</summary>
public sealed class SystemSessionTransitions
{
    public bool IsLocked { get; private set; }
    public bool IsDisconnected { get; private set; }
    public bool IsSuspended { get; private set; }
    public bool IsBlocked => IsLocked || IsDisconnected || IsSuspended;

    public SystemSessionTransition ApplySessionEvent(int reason)
    {
        switch (reason)
        {
            case 7: IsLocked = true; break; // WTS_SESSION_LOCK.
            case 2: // WTS_CONSOLE_DISCONNECT.
            case 4: // WTS_REMOTE_DISCONNECT.
            case 6: // WTS_SESSION_LOGOFF.
            case 11: IsDisconnected = true; break; // WTS_SESSION_TERMINATE.
            case 8: IsLocked = false; break; // WTS_SESSION_UNLOCK.
            case 1: // WTS_CONSOLE_CONNECT.
            case 3: // WTS_REMOTE_CONNECT.
            case 5: IsDisconnected = false; break; // WTS_SESSION_LOGON.
            case 15: break; // WTS_SESSION_DESKTOP_READY does not constitute an unlock.
            default: return default;
        }
        return new(true, reason is 2 or 4 or 6 or 7 or 11, !IsBlocked);
    }

    public SystemSessionTransition ApplyPowerEvent(int reason)
    {
        switch (reason)
        {
            case 4: IsSuspended = true; break; // PBT_APMSUSPEND.
            case 6: // PBT_APMRESUMECRITICAL.
            case 7: // PBT_APMRESUMESUSPEND.
            case 18: IsSuspended = false; break; // PBT_APMRESUMEAUTOMATIC.
            default: return default;
        }
        // Resume interrupts an old lock even when its suspend notification was lost.
        return new(true, true, !IsBlocked);
    }

    public bool CanAcceptDesktop(bool readSucceeded, bool isInput) => !IsBlocked && readSucceeded && isInput;
}

public readonly record struct SystemSessionTransition(bool Recognized, bool Interrupted, bool CheckDesktop);

/// <summary>Observes Windows without changing its desktop, lock or power state.</summary>
public sealed class WindowsSystemSessionMonitor : ISystemSessionMonitor
{
    private const int WmWtsSessionChange = 0x02B1;
    private const int WmPowerBroadcast = 0x0218;
    private const uint NotifyForThisSession = 0;
    private const int UserObjectIsInput = 6;
    private readonly Thread _thread;
    private readonly object _stateGate = new();
    private readonly SystemSessionTransitions _transitions = new();
    private readonly IScreenLockDiagnostics? _diagnostics;
    private SystemSessionState _state = new(false, 0, "正在确认 Windows 会话状态，临时锁定暂不可用。");
    private Dispatcher? _dispatcher;
    private HwndSource? _source;
    private DispatcherTimer? _retryTimer;
    private DispatcherTimer? _desktopTimer;
    private uint _sessionId;
    private bool _registered;
    private bool _awaitingDesktop;
    private int _disposed;

    public SystemSessionState State => Volatile.Read(ref _state);
    public event Action<SystemSessionState>? Changed;

    public WindowsSystemSessionMonitor(IScreenLockDiagnostics? diagnostics = null)
    {
        _diagnostics = diagnostics;
        _thread = new Thread(Pump) { IsBackground = true, Name = "Nebula system-session notifications" };
        _thread.SetApartmentState(ApartmentState.STA);
        _thread.Start();
    }

    private void Pump()
    {
        try
        {
            var dispatcher = Dispatcher.CurrentDispatcher;
            Volatile.Write(ref _dispatcher, dispatcher);
            if (Volatile.Read(ref _disposed) != 0) return;
            // A regular hidden top-level HWND receives WTS and power broadcasts without focus.
            _source = new HwndSource(new HwndSourceParameters("Nebula system-session notifications")
            {
                WindowStyle = 0,
                ExtendedWindowStyle = 0x08000080, // WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW.
                Width = 0, Height = 0, ParentWindow = 0
            });
            _source.AddHook(WindowProcedure);
            _retryTimer = new DispatcherTimer(DispatcherPriority.Background, dispatcher)
            { Interval = TimeSpan.FromSeconds(5) };
            _retryTimer.Tick += Retry;
            // Independent of the WPF main dispatcher and the input guard's UI heartbeat.
            _desktopTimer = new DispatcherTimer(DispatcherPriority.Send, dispatcher)
            { Interval = TimeSpan.FromSeconds(1) };
            _desktopTimer.Tick += PollDesktop;
            _diagnostics.RecordSafely("session.monitor.started");
            TryRegister();
            if (Volatile.Read(ref _disposed) == 0) Dispatcher.Run();
        }
        catch (Exception exception)
        {
            Publish(false, "无法监测 Windows 会话，临时锁定已停用。", force: true, sessionBlocked: State.IsSessionBlocked);
            _diagnostics.RecordSafely("session.monitor.failed", exception.GetType().Name, success: false);
        }
        finally
        {
            StopDesktopObservation();
            if (_retryTimer is not null) { _retryTimer.Tick -= Retry; _retryTimer = null; }
            if (_desktopTimer is not null) { _desktopTimer.Tick -= PollDesktop; _desktopTimer = null; }
            if (_source is not null)
            {
                if (_registered)
                {
                    var unregistered = WTSUnRegisterSessionNotification(_source.Handle);
                    _diagnostics.RecordSafely("session.monitor.unregistered", success: unregistered);
                }
                _registered = false;
                _source.RemoveHook(WindowProcedure);
                _source.Dispose();
                _source = null;
            }
            Publish(false, "Windows 会话监测已停止，临时锁定不可用。", sessionBlocked: State.IsSessionBlocked);
            _diagnostics.RecordSafely("session.monitor.stopped");
        }
    }

    private void TryRegister()
    {
        if (Volatile.Read(ref _disposed) != 0 || _source is null) return;
        if (!ProcessIdToSessionId(GetCurrentProcessId(), out _sessionId))
        {
            var error = Marshal.GetLastWin32Error();
            Publish(false, $"无法确认当前 Windows 会话（错误 {error}），临时锁定暂不可用。",
                sessionBlocked: ReadDesktopBlocked());
            _diagnostics.RecordSafely("session.monitor.session-id.failed", success: false, error: error);
            _retryTimer!.Start();
            return;
        }
        if (!WTSRegisterSessionNotification(_source.Handle, NotifyForThisSession))
        {
            var error = Marshal.GetLastWin32Error();
            Publish(false, $"无法注册 Windows 会话通知（错误 {error}），临时锁定暂不可用，将自动重试。",
                sessionBlocked: ReadDesktopBlocked());
            _diagnostics.RecordSafely("session.monitor.registration.failed", success: false, error: error);
            _retryTimer!.Start();
            return;
        }
        _registered = true;
        _diagnostics.RecordSafely("session.monitor.registered", $"session={_sessionId}", success: true);
        BeginDesktopReadiness();
    }

    private void Retry(object? sender, EventArgs args)
    {
        if (Volatile.Read(ref _disposed) != 0) { StopDesktopObservation(); return; }
        if (!_registered) TryRegister();
        else if (_awaitingDesktop && !_transitions.IsBlocked) CheckDesktop();
        else _retryTimer?.Stop();
    }

    private void PollDesktop(object? sender, EventArgs args)
    {
        if (Volatile.Read(ref _disposed) != 0 || !_registered || _transitions.IsBlocked || !State.IsInteractive)
        { _desktopTimer?.Stop(); return; }
        CheckDesktop(poll: true);
    }

    private nint WindowProcedure(nint hwnd, int message, nint wParam, nint lParam, ref bool handled)
    {
        if (Volatile.Read(ref _disposed) != 0 || (message != WmWtsSessionChange && message != WmPowerBroadcast)) return 0;
        try
        {
            var reason = wParam.ToInt32();
            if (message == WmPowerBroadcast)
            {
                var transition = _transitions.ApplyPowerEvent(reason);
                if (!transition.Recognized) return 0;
                handled = true;
                HandleTransition(transition, reason == 4
                    ? "Windows 即将进入睡眠，临时锁定已结束。"
                    : "Windows 已从睡眠恢复，旧临时锁定已结束。");
                _diagnostics.RecordSafely("session.power.notification", $"code={reason}; blocked={_transitions.IsBlocked}");
                return 1; // Allow the OS to continue its power transition.
            }
            if (message != WmWtsSessionChange || !_registered ||
                unchecked((uint)lParam.ToInt64()) != _sessionId) return 0;
            var sessionTransition = _transitions.ApplySessionEvent(reason);
            if (!sessionTransition.Recognized) return 0;
            handled = true;
            HandleTransition(sessionTransition, reason == 7
                ? "Windows 已接管系统锁屏，临时锁定已结束。"
                : "Windows 会话已断开，临时锁定已结束。");
            _diagnostics.RecordSafely("session.wts.notification", $"code={reason}; blocked={_transitions.IsBlocked}");
        }
        catch (Exception exception)
        {
            StopDesktopObservation();
            Publish(false, "无法确认 Windows 会话变化，临时锁定已停用。", force: true, sessionBlocked: State.IsSessionBlocked);
            _diagnostics.RecordSafely("session.notification.failed", exception.GetType().Name, success: false);
        }
        return 0;
    }

    private void HandleTransition(SystemSessionTransition transition, string interruptionMessage)
    {
        if (transition.Interrupted)
        {
            StopDesktopObservation();
            // Input release is synchronous and precedes diagnostic writes and readiness checks.
            Publish(false, interruptionMessage, force: true, sessionBlocked: true);
        }
        if (transition.CheckDesktop) BeginDesktopReadiness(force: true);
        else if (_transitions.IsBlocked) StopDesktopObservation();
    }

    private void BeginDesktopReadiness(bool force = false)
    {
        if (_transitions.IsBlocked) { StopDesktopObservation(); return; }
        _awaitingDesktop = true;
        // A sleep transition may have paused a failed WTS registration attempt as well.
        if (!_registered) { _retryTimer?.Start(); return; }
        CheckDesktop(force);
    }

    private void StopDesktopObservation()
    {
        _awaitingDesktop = false;
        _desktopTimer?.Stop();
        _retryTimer?.Stop();
    }

    private void CheckDesktop(bool force = false, bool poll = false)
    {
        if (!_registered || (!_awaitingDesktop && !poll) || _transitions.IsBlocked ||
            Volatile.Read(ref _disposed) != 0) return;
        var readSucceeded = TryReadInputDesktop(out var isInput, out var error);
        if (!readSucceeded)
        {
            _desktopTimer?.Stop(); _awaitingDesktop = true;
            Publish(false, $"无法确认 Windows 输入桌面（错误 {error}），临时锁定暂不可用。", force || poll,
                sessionBlocked: State.IsSessionBlocked);
            _diagnostics.RecordSafely("session.desktop.read.failed", poll ? "periodic" : "readiness", success: false, error: error);
            _retryTimer?.Start();
            return;
        }
        if (!_transitions.CanAcceptDesktop(readSucceeded, isInput))
        {
            _desktopTimer?.Stop(); _awaitingDesktop = true;
            Publish(false, "Windows 输入桌面尚未就绪，临时锁定暂不可用。", force || poll, sessionBlocked: true);
            if (poll) _diagnostics.RecordSafely("session.desktop.interrupted", "not-input", success: false);
            // Secure-desktop switches without WTS unlock still recover through readiness retries.
            // Explicit WTS lock/disconnect and power suspend latches prohibit these retries.
            _retryTimer?.Start();
            return;
        }
        _awaitingDesktop = false;
        _retryTimer?.Stop();
        var wasInteractive = State.IsInteractive;
        Publish(true, "Windows 当前会话和输入桌面已就绪。", force);
        if (!wasInteractive) _diagnostics.RecordSafely("session.desktop.ready", success: true);
        _desktopTimer?.Start();
    }

    private static bool ReadDesktopBlocked() => TryReadInputDesktop(out var isInput, out _) && !isInput;

    private static bool TryReadInputDesktop(out bool isInput, out int error)
    {
        var desktop = GetThreadDesktop(GetCurrentThreadId());
        if (desktop == 0 || !GetUserObjectInformation(desktop, UserObjectIsInput, out var nativeIsInput, sizeof(int), out _))
        {
            isInput = false; error = Marshal.GetLastWin32Error();
            return false;
        }
        isInput = nativeIsInput != 0; error = 0;
        return true;
    }

    private void Publish(bool isInteractive, string message, bool force = false, bool sessionBlocked = false)
    {
        SystemSessionState next;
        lock (_stateGate)
        {
            var current = _state;
            if (!force && current.IsInteractive == isInteractive && current.Message == message &&
                current.IsSessionBlocked == sessionBlocked) return;
            next = new(isInteractive, current.Version + 1, message, sessionBlocked);
            Volatile.Write(ref _state, next);
        }
        // Release subscribers run first on the notification thread, never after logging or UI dispatch.
        var listeners = Changed;
        List<string>? failedListeners = null;
        if (listeners is not null)
            foreach (Action<SystemSessionState> listener in listeners.GetInvocationList())
                try { listener(next); }
                catch (Exception exception) { (failedListeners ??= []).Add(exception.GetType().Name); }
        if (failedListeners is not null)
            foreach (var failure in failedListeners)
                _diagnostics.RecordSafely("session.subscriber.failed", failure, success: false);
        _diagnostics.RecordSafely("session.state", $"interactive={isInteractive}; blocked={sessionBlocked}; version={next.Version}");
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        var dispatcher = Volatile.Read(ref _dispatcher);
        if (dispatcher is not null && !dispatcher.HasShutdownStarted)
            try { dispatcher.BeginInvokeShutdown(DispatcherPriority.Send); } catch (InvalidOperationException) { }
        if (_thread != Thread.CurrentThread && _thread.IsAlive) _thread.Join(TimeSpan.FromSeconds(2));
    }

    [DllImport("wtsapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool WTSRegisterSessionNotification(nint hwnd, uint flags);
    [DllImport("wtsapi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool WTSUnRegisterSessionNotification(nint hwnd);
    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ProcessIdToSessionId(uint processId, out uint sessionId);
    [DllImport("kernel32.dll")] private static extern uint GetCurrentProcessId();
    [DllImport("kernel32.dll")] private static extern uint GetCurrentThreadId();
    [DllImport("user32.dll", SetLastError = true)] private static extern nint GetThreadDesktop(uint threadId);
    [DllImport("user32.dll", EntryPoint = "GetUserObjectInformationW", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetUserObjectInformation(nint handle, int index, out int information,
        uint length, out uint needed);
}

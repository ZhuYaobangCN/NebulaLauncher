using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Automation;
using NebulaLauncher.Application.Widgets;

namespace NebulaLauncher.Infrastructure.Windows.Widgets;

/// <summary>Reads desktop item geometry without reading names, paths, selection or file contents.</summary>
internal sealed class WindowsDesktopIconBoundsSource : IDesktopIconBoundsSource
{
    private readonly WidgetDesktopTargets _targets;
    private readonly IDesktopIconBoundsNative _native;
    private readonly SemaphoreSlim _reads = new(1, 1);
    private readonly Action<DesktopIconNativeEvent> _callback;
    private readonly uint _shellProcess;
    private nint _hook;
    private int _disposed;

    internal WindowsDesktopIconBoundsSource(WidgetDesktopTargets targets) : this(targets, new DesktopIconBoundsNative()) { }

    internal WindowsDesktopIconBoundsSource(WidgetDesktopTargets targets, IDesktopIconBoundsNative native)
    {
        _targets = targets; _native = native;
        _shellProcess = _native.Process(_native.ShellWindow());
        ValidateTargets();
        _callback = OnNativeEvent;
        _hook = _native.Subscribe(_shellProcess, _callback);
        if (_hook == 0) throw new InvalidOperationException("无法监听桌面图标位置变化。");
    }

    public event Action? Changed;

    public async Task<IReadOnlyList<DesktopIconBounds>> ReadAsync(CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        await _reads.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
            // Thread-pool workers are MTA. Do not abandon a running provider call and start another
            // on cancellation: the next read waits until this worker has actually finished.
            return await Task.Run(() => ReadCore(cancellationToken), CancellationToken.None).ConfigureAwait(false);
        }
        finally { _reads.Release(); }
    }

    private ReadOnlyCollection<DesktopIconBounds> ReadCore(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ValidateTargets();
        var elements = _native.ReadElements(_targets.InputParent, cancellationToken);
        var rectangles = new List<DesktopIconBounds>(elements.Count);
        foreach (var element in elements)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (element.IsOffscreen) continue;
            if (element.Kind is not (DesktopIconElementKind.Item or DesktopIconElementKind.InlineEdit))
                throw new InvalidOperationException("桌面图标的边界信息不完整。");
            var right = element.Left + element.Width; var bottom = element.Top + element.Height;
            if (!double.IsFinite(element.Left) || !double.IsFinite(element.Top) ||
                !double.IsFinite(right) || !double.IsFinite(bottom) ||
                element.Width <= 0 || element.Height <= 0 ||
                element.Left < int.MinValue || element.Top < int.MinValue || right > int.MaxValue || bottom > int.MaxValue)
                throw new InvalidOperationException("无法安全读取桌面图标的位置。");
            // UI Automation returns physical screen coordinates; round outward to protect whole labels.
            rectangles.Add(new((int)Math.Floor(element.Left), (int)Math.Floor(element.Top),
                (int)Math.Ceiling(right), (int)Math.Ceiling(bottom)));
        }
        cancellationToken.ThrowIfCancellationRequested();
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        ValidateTargets();
        return Array.AsReadOnly(rectangles.Distinct().ToArray());
    }

    private void ValidateTargets()
    {
        if (_shellProcess == 0 || _native.Process(_native.ShellWindow()) != _shellProcess ||
            _targets.DisplayParent == 0 || _targets.IconView == 0 || _targets.InputParent == 0 ||
            !_native.IsVisible(_targets.DisplayParent) || !_native.IsVisible(_targets.IconView) || !_native.IsVisible(_targets.InputParent) ||
            _native.Process(_targets.DisplayParent) != _shellProcess || _native.Process(_targets.IconView) != _shellProcess ||
            _native.Process(_targets.InputParent) != _shellProcess ||
            _native.ClassName(_targets.DisplayParent) is not ("Progman" or "WorkerW") ||
            _native.ClassName(_targets.IconView) != "SHELLDLL_DefView" || _native.ClassName(_targets.InputParent) != "SysListView32" ||
            _native.Parent(_targets.IconView) != _targets.DisplayParent || _native.Parent(_targets.InputParent) != _targets.IconView)
            throw new InvalidOperationException("桌面图标层已变化，组件正在等待桌面恢复。");
    }

    private void OnNativeEvent(DesktopIconNativeEvent activity)
    {
        if (Volatile.Read(ref _disposed) != 0 || _hook == 0 || activity.Window == 0 ||
            activity.ObjectId is not (0 or -4) || !IsRelevantEvent(activity.Event)) return;
        var known = activity.Window == _targets.DisplayParent || activity.Window == _targets.IconView || activity.Window == _targets.InputParent;
        if (!known && (_native.Process(activity.Window) != _shellProcess || !_native.IsDescendant(_targets.InputParent, activity.Window))) return;
        // No UI Automation or blocking work here. The attachment schedules and coalesces its refresh.
        Changed?.Invoke();
    }

    internal static bool IsRelevantEvent(uint value) => value is 0x8000 or 0x8001 or 0x8002 or 0x8003 or 0x8004 or
        0x8006 or 0x8007 or 0x8008 or 0x8009 or 0x800A or 0x800B or 0x800C or 0x800F;

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        var hook = Interlocked.Exchange(ref _hook, 0);
        if (hook != 0) _native.Unsubscribe(hook);
        Changed = null;
        // A cancelled COM call can still be in flight. Its finally block must remain able to release _reads.
    }
}

internal enum DesktopIconElementKind { Unknown, Item, InlineEdit }
internal readonly record struct DesktopIconElementGeometry(DesktopIconElementKind Kind, bool IsOffscreen, double Left, double Top, double Width, double Height);
internal readonly record struct DesktopIconNativeEvent(uint Event, nint Window, int ObjectId, int ChildId);

internal interface IDesktopIconBoundsNative
{
    nint ShellWindow();
    uint Process(nint window);
    nint Parent(nint window);
    bool IsVisible(nint window);
    string ClassName(nint window);
    bool IsDescendant(nint parent, nint window);
    IReadOnlyList<DesktopIconElementGeometry> ReadElements(nint listView, CancellationToken cancellationToken);
    nint Subscribe(uint process, Action<DesktopIconNativeEvent> callback);
    void Unsubscribe(nint subscription);
}

internal sealed class DesktopIconBoundsNative : IDesktopIconBoundsNative
{
    private WinEventCallback? _callback;

    public nint ShellWindow() => GetShellWindow();
    public uint Process(nint window) { _ = GetWindowThreadProcessId(window, out var process); return process; }
    public nint Parent(nint window) => GetParent(window);
    public bool IsVisible(nint window) => IsWindowVisible(window);
    public string ClassName(nint window) { var name = new StringBuilder(64); _ = GetClassName(window, name, name.Capacity); return name.ToString(); }
    public bool IsDescendant(nint parent, nint window) => IsChild(parent, window);

    public IReadOnlyList<DesktopIconElementGeometry> ReadElements(nint listView, CancellationToken cancellationToken)
    {
        if (Thread.CurrentThread.GetApartmentState() != ApartmentState.MTA)
            throw new InvalidOperationException("桌面图标信息必须在后台读取。");
        cancellationToken.ThrowIfCancellationRequested();
        var root = AutomationElement.FromHandle(listView);
        var cache = new CacheRequest { AutomationElementMode = AutomationElementMode.None, TreeScope = TreeScope.Element };
        cache.Add(AutomationElement.ControlTypeProperty); cache.Add(AutomationElement.BoundingRectangleProperty); cache.Add(AutomationElement.IsOffscreenProperty);
        var condition = new OrCondition(new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.ListItem),
            new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Edit));
        AutomationElementCollection elements;
        using (cache.Activate()) elements = root.FindAll(TreeScope.Children, condition);
        var result = new List<DesktopIconElementGeometry>(elements.Count);
        foreach (AutomationElement element in elements)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var properties = element.Cached;
            var kind = properties.ControlType == ControlType.ListItem ? DesktopIconElementKind.Item :
                properties.ControlType == ControlType.Edit ? DesktopIconElementKind.InlineEdit : DesktopIconElementKind.Unknown;
            var bounds = properties.BoundingRectangle;
            result.Add(new(kind, properties.IsOffscreen, bounds.Left, bounds.Top, bounds.Width, bounds.Height));
        }
        return result;
    }

    public nint Subscribe(uint process, Action<DesktopIconNativeEvent> callback)
    {
        _callback = (_, eventType, window, objectId, childId, _, _) => callback(new(eventType, window, objectId, childId));
        var hook = SetWinEventHook(0x8000, 0x800F, 0, _callback, process, 0, 0x2); // OUTOFCONTEXT | SKIPOWNPROCESS
        if (hook == 0) { _callback = null; throw new Win32Exception(Marshal.GetLastPInvokeError(), "无法监听桌面图标变化。"); }
        return hook;
    }

    public void Unsubscribe(nint subscription)
    {
        if (!UnhookWinEvent(subscription)) throw new Win32Exception(Marshal.GetLastPInvokeError(), "无法释放桌面图标监听。");
        _callback = null;
    }

    private delegate void WinEventCallback(nint hook, uint eventType, nint window, int objectId, int childId, uint thread, uint time);
    [DllImport("user32.dll")] private static extern nint GetShellWindow();
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(nint window, out uint process);
    [DllImport("user32.dll")] private static extern nint GetParent(nint window);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool IsWindowVisible(nint window);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool IsChild(nint parent, nint child);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(nint window, StringBuilder name, int capacity);
    [DllImport("user32.dll", SetLastError = true)] private static extern nint SetWinEventHook(uint min, uint max, nint module, WinEventCallback callback, uint process, uint thread, uint flags);
    [DllImport("user32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool UnhookWinEvent(nint hook);
}

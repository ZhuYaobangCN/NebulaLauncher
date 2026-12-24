using NebulaLauncher.Application.Widgets;

namespace NebulaLauncher.Infrastructure.Windows.Widgets;

/// <summary>Owns composition companions, but never reparents or owns the application's WPF sources.</summary>
public sealed class WindowsWidgetDesktopPlatform : IWidgetDesktopPlatform
{
    private readonly IWidgetDesktopNative _native;
    private readonly Func<WidgetDesktopTargets, IDesktopIconBoundsSource> _readers;
    private readonly Action<Action>? _dispatch;
    private readonly TimeProvider _time;

    public WindowsWidgetDesktopPlatform(Action<Action>? dispatch = null)
        : this(new WidgetDesktopNative(), targets => new WindowsDesktopIconBoundsSource(targets), dispatch, TimeProvider.System) { }

    internal WindowsWidgetDesktopPlatform(IWidgetDesktopNative native,
        Func<WidgetDesktopTargets, IDesktopIconBoundsSource> readers, Action<Action>? dispatch, TimeProvider? time = null)
    { _native = native; _readers = readers; _dispatch = dispatch; _time = time ?? TimeProvider.System; }

    // Creation requests the shared Shell layer; attachment health checks remain strictly read-only.
    public WidgetDesktopTargets GetTargets() => _native.PrepareTargets();

    public IWidgetDesktopAttachment Attach(nint inputWindow, nint displayWindow, WidgetDesktopTargets targets)
    {
        var dispatch = _dispatch;
        if (dispatch is null)
        {
            var context = SynchronizationContext.Current ?? throw new InvalidOperationException("桌面组件需要界面线程调度器。");
            dispatch = action => context.Post(_ => action(), null);
        }
        if (inputWindow == 0 || displayWindow == 0 || inputWindow == displayWindow || !_native.TargetsCurrent(targets) ||
            !_native.IsOwnedChild(inputWindow, targets.InputParent) || !_native.IsOwnedChild(displayWindow, targets.DisplayParent))
            throw new InvalidOperationException("桌面组件窗口或桌面宿主已失效。");
        if (!_native.SameDpiContext(inputWindow, targets.InputParent) || !_native.SameDpiContext(displayWindow, targets.DisplayParent))
            throw new InvalidOperationException("桌面与组件的显示缩放环境不兼容。");
        return new Attachment(_native, _readers, dispatch, _time, inputWindow, displayWindow, targets);
    }

    private sealed class Attachment : IWidgetDesktopAttachment
    {
        private static readonly TimeSpan RetryDelay = TimeSpan.FromSeconds(5);
        private readonly IWidgetDesktopNative _native;
        private readonly IDesktopIconBoundsSource _reader;
        private readonly IWidgetDesktopComposition _composition;
        private readonly Action<Action> _dispatch;
        private readonly TimeProvider _time;
        private readonly int _ownerThread = Environment.CurrentManagedThreadId;
        private readonly nint _input, _display, _companion;
        private readonly WidgetDesktopTargets _targets;
        private readonly CancellationTokenSource _lifetime = new();
        private WidgetDesktopBounds? _bounds;
        private DesktopIconBounds[]? _icons;
        private bool _visible, _reading, _pendingRead, _hasFailure, _nativeFailed;
        private volatile bool _disposed, _dispatchFailed;
        private long _generation, _failureTimestamp;
        private string? _reportedError;

        internal Attachment(IWidgetDesktopNative native, Func<WidgetDesktopTargets, IDesktopIconBoundsSource> readers,
            Action<Action> dispatch, TimeProvider time, nint input, nint display, WidgetDesktopTargets targets)
        {
            _native = native; _dispatch = dispatch; _time = time; _input = input; _display = display; _targets = targets;
            nint companion = 0; IWidgetDesktopComposition? composition = null; IDesktopIconBoundsSource? reader = null;
            try
            {
                _native.SetInputRegion(input, null, []);
                _native.Show(input, false); _native.Show(display, false);
                companion = _native.CreateCompanion(targets.DisplayParent);
                composition = _native.Compose(companion, display);
                reader = readers(targets);
                _companion = companion; _composition = composition; _reader = reader;
                _reader.Changed += DesktopChanged;
            }
            catch
            {
                // Rollback must preserve the creation failure and still release the later resources
                // if an individual provider or native handle refuses cleanup.
                Cleanup(() => reader?.Dispose()); Cleanup(() => composition?.Dispose());
                if (companion != 0) Cleanup(() => _native.DestroyCompanion(companion));
                Cleanup(_lifetime.Dispose); throw;
            }
        }

        public bool IsAlive => !_disposed && !_nativeFailed && !_dispatchFailed && _composition.IsAlive &&
            _native.TargetsCurrent(_targets) && _native.IsOwnedChild(_input, _targets.InputParent) &&
            _native.IsOwnedChild(_display, _targets.DisplayParent) && _native.IsCompanion(_companion);
        public event Action<string>? Failed;

        public void SetBounds(WidgetDesktopBounds bounds)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (bounds.Width <= 0 || bounds.Height <= 0 || bounds.CutSize < 0) throw new ArgumentOutOfRangeException(nameof(bounds));
            RequireAlive();
            try
            {
                _native.SetInputRegion(_input, null, []);
                _native.Move(_input, _targets.InputParent, bounds, 0);
                _native.Move(_display, _targets.DisplayParent, bounds, _targets.IconView);
                _native.Move(_companion, _targets.DisplayParent, bounds, _targets.IconView);
                _bounds = bounds;
                ApplyInput();
                if (_visible && _icons is null) { _pendingRead = true; StartRead(); }
            }
            catch (Exception error) { NativeFailure(error); throw; }
        }

        public void SetVisible(bool visible)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (!visible)
            {
                _visible = false; _generation++; _icons = null; _pendingRead = false;
                ClearInput();
                if (_native.IsOwnedChild(_display, _targets.DisplayParent)) _native.Show(_display, false);
                if (_native.IsCompanion(_companion)) _native.Show(_companion, false);
                return;
            }
            RequireAlive();
            if (_visible == visible) { if (visible) StartRead(); return; }
            _visible = visible; _generation++; _icons = null; _pendingRead = visible;
            try
            {
                _native.SetInputRegion(_input, null, []); _native.Show(_input, false);
                _native.Show(_display, visible); _native.Show(_companion, visible);
                if (visible) StartRead();
            }
            catch (Exception error) { NativeFailure(error); throw; }
        }

        public void RefreshDesktop()
        {
            if (_disposed) return;
            RequireAlive();
            InvalidateIcons();
        }

        public void RetryPendingInput()
        {
            if (_disposed || !_hasFailure) return;
            StartRead();
        }

        private void DesktopChanged()
        {
            // WinEvent callbacks must never see subscriber exceptions.
            try { OnOwner(() => { if (!_disposed) InvalidateIcons(); }); }
            catch { _dispatchFailed = true; }
        }

        private void InvalidateIcons()
        {
            if (_disposed) return;
            _generation++; _icons = null; _pendingRead = _visible;
            try { ClearInput(); StartRead(); }
            catch (Exception error) { NativeFailure(error); }
        }

        private void StartRead()
        {
            if (_disposed || !_visible || _bounds is null || !_pendingRead || _reading || _nativeFailed) return;
            if (_hasFailure && _time.GetElapsedTime(_failureTimestamp) < RetryDelay) return;
            _pendingRead = false; _reading = true;
            _ = ReadIconsAsync(_generation);
        }

        private async Task ReadIconsAsync(long generation)
        {
            IReadOnlyList<DesktopIconBounds>? icons = null; Exception? failure = null;
            try { icons = await _reader.ReadAsync(_lifetime.Token).ConfigureAwait(false); }
            catch (Exception error) { failure = error; }
            if (_disposed) return;
            try { OnOwner(() => CompleteRead(generation, icons, failure)); }
            catch { _dispatchFailed = true; }
        }

        private void CompleteRead(long generation, IReadOnlyList<DesktopIconBounds>? icons, Exception? failure)
        {
            _reading = false;
            if (_disposed) return;
            if (generation == _generation && _visible)
            {
                try
                {
                    if (failure is not null) throw new InvalidOperationException("桌面图标区域暂时无法读取，组件鼠标操作已暂停。", failure);
                    if (icons is null || icons.Any(icon => icon.Right < icon.Left || icon.Bottom < icon.Top))
                        throw new InvalidOperationException("桌面图标区域无效，组件鼠标操作已暂停。");
                    _icons = icons.ToArray(); _hasFailure = false; _reportedError = null;
                    ApplyInput();
                }
                catch (Exception error)
                {
                    _icons = null; _hasFailure = true; _pendingRead = _visible; _failureTimestamp = _time.GetTimestamp();
                    try { ClearInput(); } catch { _nativeFailed = true; }
                    Report(error.Message);
                }
            }
            StartRead(); // An invalidated in-flight request completes before a fresh request can start.
        }

        private void ApplyInput()
        {
            if (!_visible || _bounds is null || _icons is null) return;
            RequireAlive();
            _native.SetInputRegion(_input, _bounds, _icons);
            _native.Show(_input, true);
        }

        private void ClearInput()
        {
            if (!_native.IsOwnedChild(_input, _targets.InputParent)) return;
            _native.SetInputRegion(_input, null, []); _native.Show(_input, false);
        }
        private void RequireAlive()
        {
            if (IsAlive) return;
            try { ClearInput(); } catch { }
            throw new InvalidOperationException("桌面组件的宿主已改变，请重新启用组件。");
        }
        private void NativeFailure(Exception error)
        {
            _nativeFailed = true;
            try { ClearInput(); } catch { }
            Report("桌面组件窗口未能更新：" + error.Message);
        }
        private void Report(string message)
        {
            if (_disposed || _reportedError == message) return;
            _reportedError = message;
            try { Failed?.Invoke(message); } catch { /* UI failure must not escape native event callbacks. */ }
        }
        private void OnOwner(Action action)
        {
            if (_disposed) return;
            if (Environment.CurrentManagedThreadId == _ownerThread) action(); else _dispatch(action);
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true; _visible = false; _generation++;
            Cleanup(() => _reader.Changed -= DesktopChanged);
            Cleanup(_lifetime.Cancel);
            Cleanup(ClearInput);
            Cleanup(() => { if (_native.IsOwnedChild(_display, _targets.DisplayParent)) _native.Show(_display, false); });
            Cleanup(() => { if (_native.IsCompanion(_companion)) _native.Show(_companion, false); });
            Cleanup(_reader.Dispose); Cleanup(_composition.Dispose);
            Cleanup(() => _native.DestroyCompanion(_companion)); Cleanup(_lifetime.Dispose);
        }

        // Disposal also runs while replacing a lost Shell host. A failed cleanup must not prevent
        // the application from releasing its borrowed WPF sources or disposing its other widgets.
        private static void Cleanup(Action action) { try { action(); } catch { } }
    }
}

internal interface IWidgetDesktopComposition : IDisposable { bool IsAlive { get; } }

internal interface IWidgetDesktopNative
{
    WidgetDesktopTargets GetTargets();
    WidgetDesktopTargets PrepareTargets() => GetTargets();
    bool TargetsCurrent(WidgetDesktopTargets targets);
    bool IsOwnedChild(nint window, nint parent);
    bool SameDpiContext(nint window, nint parent);
    bool IsCompanion(nint window);
    nint CreateCompanion(nint parent);
    IWidgetDesktopComposition Compose(nint companion, nint displayWindow);
    void Move(nint window, nint parent, WidgetDesktopBounds bounds, nint insertAfter);
    void Show(nint window, bool visible);
    void SetInputRegion(nint inputWindow, WidgetDesktopBounds? bounds, IReadOnlyList<DesktopIconBounds> icons);
    void DestroyCompanion(nint window);
}

using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shapes;
using NebulaLauncher.Application.Widgets;

namespace NebulaLauncher.App.Widgets;

/// <summary>One interactive WPF tree, with a live visual projection beneath the desktop icons.</summary>
internal sealed class WidgetDesktopProjection : IDisposable
{
    private readonly WidgetFrame _frame;
    private readonly Grid _inputRoot = new() { Background = new SolidColorBrush(Color.FromArgb(1, 0, 0, 0)) };
    private readonly Border _inputContent = new() { Opacity = 0 };
    private readonly VisualBrush _brush;
    private readonly Rectangle _displayRoot;
    private readonly HwndSourceHook _hook;
    private HwndSource? _input, _display;
    private IWidgetDesktopAttachment? _attachment;
    private WidgetDesktopBounds _bounds;
    private bool _disposed, _mounted;

    public WidgetDesktopProjection(IWidgetDesktopPlatform platform, WidgetFrame frame, Size size, HwndSourceHook hook)
    {
        _frame = frame; _hook = hook;
        _brush = new VisualBrush { Stretch = Stretch.Fill, AlignmentX = AlignmentX.Left, AlignmentY = AlignmentY.Top,
            ViewboxUnits = BrushMappingMode.Absolute };
        _displayRoot = new Rectangle { Fill = _brush, IsHitTestVisible = false };
        _inputRoot.Children.Add(_inputContent);
        try
        {
            var targets = platform.GetTargets();
            var scale = Dpi(targets.InputParent);
            var width = Math.Max(1, (int)Math.Ceiling(size.Width * scale));
            var height = Math.Max(1, (int)Math.Ceiling(size.Height * scale));
            _input = CreateSource("Nebula widget input", targets.InputParent, width, height, disabled: false);
            _input.AddHook(_hook); _input.RootVisual = _inputRoot;
            _display = CreateSource("Nebula widget display", targets.DisplayParent, width, height, disabled: true);
            _display.RootVisual = _displayRoot;
            MountFrame();
            _attachment = platform.Attach(_input.Handle, _display.Handle, targets);
            _attachment.Failed += OnFailure;
            Resize(size);
        }
        catch
        {
            try { Dispose(); }
            catch (Exception cleanup) { System.Diagnostics.Trace.TraceWarning("Widget projection rollback failed: {0}", cleanup.Message); }
            throw;
        }
    }

    public event Action<string>? Failed;
    public nint Handle => _input?.Handle ?? 0;
    public bool IsClosed => _disposed || _input?.IsDisposed == true || _display?.IsDisposed == true || _attachment?.IsAlive == false;

    private static HwndSource CreateSource(string title, nint parent, int width, int height, bool disabled) => new(new HwndSourceParameters(title)
    {
        ParentWindow = parent, WindowStyle = 0x40000000 | (disabled ? 0x08000000 : 0),
        ExtendedWindowStyle = 0x08000080, Width = width, Height = height,
        UsesPerPixelOpacity = false, UsesPerPixelTransparency = true
    });

    public void MountFrame()
    {
        if (_disposed || _mounted) return;
        _inputContent.Child = _frame; _brush.Visual = _frame; _mounted = true;
    }

    public void ReleaseFrame()
    {
        if (!_mounted) return;
        _brush.Visual = null; _inputContent.Child = null; _mounted = false;
    }

    public void Resize(Size size)
    {
        if (_disposed || _input is null || _display is null) return;
        var inputScale = Dpi(_input.Handle); var displayScale = Dpi(_display.Handle);
        var width = Math.Max(1, (int)Math.Ceiling(size.Width * inputScale));
        var height = Math.Max(1, (int)Math.Ceiling(size.Height * inputScale));
        _inputRoot.Width = size.Width; _inputRoot.Height = size.Height;
        _displayRoot.Width = width / displayScale; _displayRoot.Height = height / displayScale;
        _brush.Viewbox = new(0, 0, size.Width, size.Height);
        var bounds = _bounds with { Width = width, Height = height, CutSize = (int)Math.Ceiling(_frame.CutSize * inputScale) };
        if (bounds != _bounds) { _bounds = bounds; _attachment?.SetBounds(bounds); }
        _inputRoot.Measure(size); _inputRoot.Arrange(new Rect(size)); _inputRoot.UpdateLayout();
        var displaySize = new Size(_displayRoot.Width, _displayRoot.Height);
        _displayRoot.Measure(displaySize); _displayRoot.Arrange(new Rect(displaySize)); _displayRoot.UpdateLayout();
    }

    public void Move(int x, int y)
    {
        if (_disposed) return;
        var bounds = _bounds with { X = x, Y = y };
        if (bounds == _bounds) return;
        _bounds = bounds; _attachment?.SetBounds(bounds);
    }

    public void SetVisible(bool visible) => _attachment?.SetVisible(visible && _mounted && !_disposed);
    public void RefreshDesktop() => _attachment?.RefreshDesktop();
    public void RetryPendingInput() => _attachment?.RetryPendingInput();
    private void OnFailure(string message) { if (!_disposed) Failed?.Invoke(message); }
    private static double Dpi(nint window)
    {
        var dpi = window == 0 ? 0 : GetDpiForWindow(window);
        return dpi == 0 ? 1 : dpi / 96d;
    }

    public void Dispose()
    {
        if (_disposed) return; _disposed = true;
        try
        {
            if (_attachment is not null)
            {
                var attachment = _attachment; _attachment = null;
                attachment.Failed -= OnFailure; attachment.Dispose();
            }
        }
        finally
        {
            try { ReleaseFrame(); }
            finally
            {
                try { if (_display is not null) { var source = _display; _display = null; ReleaseSource(source); } }
                finally { if (_input is not null) { var source = _input; _input = null; source.RemoveHook(_hook); ReleaseSource(source); } }
            }
        }
    }

    private static void ReleaseSource(HwndSource source)
    { try { source.RootVisual = null; } finally { source.Dispose(); } }

    [DllImport("user32.dll")] private static extern uint GetDpiForWindow(nint window);
}

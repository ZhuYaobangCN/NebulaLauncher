using System.Runtime.InteropServices;
using System.Text.Json;
using Path = System.IO.Path;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Interop;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using System.Windows.Threading;
using NebulaLauncher.App.Widgets;
using NebulaLauncher.Application.Widgets;
using NebulaLauncher.Core.Models;
using NebulaLauncher.Infrastructure.Windows.Widgets;

namespace NebulaLauncher.DesktopChecks;

internal static class DesktopWidgetProjectionChecks
{
    private static readonly DateTimeOffset Deadline = new(2026, 11, 1, 12, 0, 0, TimeSpan.Zero);

    internal static void Run()
    {
        var previous = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));
        try
        {
            CheckFloatingDateDoesNotUseDesktopProjection();
            foreach (var kind in new[] { DesktopWidgetKind.SystemStatus, DesktopWidgetKind.AudioSpectrum, DesktopWidgetKind.AiUsage })
            {
                CheckSourcesAndLiveProjection(kind);
                CheckRefreshAndVisibility(kind);
                CheckSettingsHandoff(kind);
                CheckPreopenedSettings(kind);
                CheckShowFailure(kind);
                CheckReleaseOnlyResize(kind);
                CheckDisposalAndInvalidation(kind);
            }
            CheckSpectrumSkinProjection();
        }
        finally { SynchronizationContext.SetSynchronizationContext(previous); }
        Console.WriteLine("PASS: date countdown uses a hidden top-level floating source even when a desktop platform is supplied, preserves modifier/editor interaction and saved geometry without requesting or attaching desktop targets; status/audio desktop input/display sources retain one interactive tree, transparent input pixels and a live unfaded projection, hidden child HWNDs, stable resize/refresh handles, release-only resize persistence, settings handoff and save rollback, show failure retry, and attachment-before-source disposal; both spectrum skins retain projected silent/measured pixels through resize and settings handoff; owned hidden windows and fixture visibility only, no real audio.");
    }

    private static void CheckFloatingDateDoesNotUseDesktopProjection()
    {
        using var fixture = new Fixture(DesktopWidgetKind.Date);
        var window = fixture.Window; var frame = window.SnapshotSurface;
        var original = fixture.Item; var snapshot = fixture.Controller.Items.ToArray();
        var floating = new WidgetWindowPresentation(WidgetWindowLayer.Topmost, true, false);
        Require(window.Topmost && window.NormalPresentation == floating && window.CurrentPresentation == floating &&
            ReferenceEquals(window.Content, frame) && !window.IsVisible && fixture.Platform.TargetRequests == 0 &&
            fixture.Platform.Attachments.Count == 0,
            "Supplying a desktop platform routed a floating date countdown into the desktop icon layer.");

        // EnsureHandle creates only a hidden HWND. SourceInitialized must use the floating
        // presenter; calling Show/Reveal here would incorrectly display a topmost test window.
        var handle = new WindowInteropHelper(window).EnsureHandle();
        Require(IsWindow(handle) && !IsWindowVisible(handle) && GetParent(handle) == 0 &&
            fixture.Presentation.Applies > 0 && fixture.Presentation.States.Last() == floating &&
            fixture.Platform.TargetRequests == 0 && fixture.Platform.Attachments.Count == 0,
            "The hidden date source bypassed its floating presenter or borrowed the desktop host.");

        window.UpdateDragModifier(true);
        Require(!window.CurrentPresentation.ClickThrough && !window.CurrentPresentation.AllowActivation &&
            window.CanStartBodyDrag(frame), "Ctrl+Alt did not make the floating date body directly adjustable.");
        window.UpdateDragModifier(false);
        Require(window.CurrentPresentation == floating && !window.CanStartBodyDrag(frame),
            "The floating date retained input interception after modifier release.");

        window.SetSettingsOpen(true); Arrange(frame, window.Width, window.Height);
        var editor = new WidgetWindowPresentation(WidgetWindowLayer.Topmost, false, true);
        window.UpdateDragModifier(false);
        Require(window.IsSettingsOpen && window.CurrentPresentation == editor && window.Topmost &&
            ReferenceEquals(window.Content, frame) && ById<DatePicker>(frame, "WidgetDate") is not null,
            "Floating date parameters did not stay interactive without the drag modifier.");
        ById<TextBox>(frame, "WidgetTitle").Text = "置顶日期";
        Require(Complete(window.SaveSettingsAsync()) && !window.IsSettingsOpen && window.CurrentPresentation == floating &&
            fixture.Item.Title == "置顶日期" && fixture.Item.Left == original.Left && fixture.Item.Top == original.Top &&
            fixture.Item.Scale == original.Scale && fixture.Item.TargetDate == original.TargetDate &&
            fixture.Timer == snapshot.Single(item => item.Id == fixture.Timer.Id) && fixture.Saves == 1,
            "Saving floating date parameters changed its position, size, target date or the running timer.");
        Require(ReferenceEquals(window.Content, frame) && !window.IsVisible && !IsWindowVisible(handle) &&
            fixture.Platform.TargetRequests == 0 && fixture.Platform.Attachments.Count == 0 &&
            fixture.Platform.ParentSources.All(parent => IsWindow(parent.Handle) && !IsWindowVisible(parent.Handle)),
            "Floating date settings created a desktop attachment, showed a window or changed a borrowed host.");
    }

    private static void CheckSourcesAndLiveProjection(DesktopWidgetKind kind)
    {
        using var fixture = new Fixture(kind);
        var window = fixture.Window; var native = fixture.Platform;
        Require(!window.IsVisible && native.Attachments.Count == 0, "A desktop projection was created before first activation.");
        window.Show();
        var attachment = native.OnlyAttachment;
        var inputRoot = Root<Grid>(attachment.Input);
        var displayRoot = Root<Rectangle>(attachment.Display);
        var inputContent = inputRoot.Children.Cast<UIElement>().Single() as Border;
        Require(inputRoot.Opacity == 1 && inputRoot.Background is SolidColorBrush { Color: { A: 1, R: 0, G: 0, B: 0 } } &&
            inputContent is { Opacity: 0 } && ReferenceEquals(inputContent.Child, window.SnapshotSurface) &&
            ReferenceEquals(window.SnapshotSurface.Parent, inputContent) && window.SnapshotSurface.Opacity == 1,
            "Input must retain the actual frame under its own zero-opacity container, over an alpha-one hit surface.");
        Require(displayRoot is { IsHitTestVisible: false, Fill: VisualBrush } &&
            displayRoot.Fill is VisualBrush { Visual: var visual } && ReferenceEquals(visual, window.SnapshotSurface),
            "The display source does not project the actual interactive frame.");
        Require(window.Content is null && ReferenceEquals(PresentationSource.FromVisual(window.SnapshotSurface), HwndSource.FromHwnd(attachment.Input)),
            "The displayed component duplicated its controls or left the interactive frame in a top-level window.");
        CheckNativeSources(fixture);

        var inputImage = Render(inputRoot);
        var inputPixels = Pixels(inputImage);
        Require(inputPixels.Where((_, index) => index % 4 == 3).All(alpha => alpha <= 1) &&
            Pixel(inputImage, inputImage.PixelWidth / 2, inputImage.PixelHeight / 2).A == 1,
            "The input source paints widget text/background instead of only the minimal hit surface.");
        var image = Render(displayRoot);
        var frameImage = Render(window.SnapshotSurface);
        var fill = ((SolidColorBrush)((WidgetFrame)window.SnapshotSurface).Background).Color;
        var sample = Pixel(image, image.PixelWidth / 2, 6);
        var expected = Pixel(frameImage, frameImage.PixelWidth / 2, 6);
        Require(sample.A == fill.A && sample.A > 1 && Near(sample, expected),
            "The live visual projection inherited input-container opacity or changed the frame's translucent fill.");
        Require(Pixel(image, 0, 0).A == 0 && Pixel(image, image.PixelWidth - 1, image.PixelHeight - 1).A == 0,
            "The projected display lost the actual frame's transparent cut corners.");
        Require(fixture.Source.Reads == 0 && fixture.AudioSource.Reads == 0 && fixture.AudioSource.Activations == 0 &&
            fixture.Saves == 0 && fixture.Presentation.Applies == 0,
            "Off-screen projection read real status/audio, persisted data or presented a real top-level window.");
    }

    private static void CheckRefreshAndVisibility(DesktopWidgetKind kind)
    {
        using var fixture = new Fixture(kind); var window = fixture.Window;
        window.Show(); var attachment = fixture.Platform.OnlyAttachment;
        var input = attachment.Input; var display = attachment.Display; var original = fixture.Item;
        var frame = window.SnapshotSurface; var initialBounds = attachment.Bounds.Last();
        window.Refresh(); window.Reveal();
        Require(fixture.Platform.Attachments.Count == 1 && attachment.Input == input && attachment.Display == display &&
            ReferenceEquals(frame, window.SnapshotSurface) && attachment.Bounds.Last() == initialBounds,
            "Ordinary refresh/reveal recreated desktop sources or changed their bounds.");

        window.PreviewScale(1.4);
        var scaled = attachment.Bounds.Last();
        var dpi = GetDpiForWindow(input) / 96d;
        Require(scaled.Width == (int)Math.Ceiling(window.Width * dpi) && scaled.Height == (int)Math.Ceiling(window.Height * dpi) &&
            scaled.CutSize == (int)Math.Ceiling(((WidgetFrame)frame).CutSize * dpi) &&
            scaled.Width > initialBounds.Width && scaled.Height > initialBounds.Height,
            "Resize failed to update physical bounds and cut size for the same projection.");
        Require(Complete(window.CommitResizeAsync(1.4)) && fixture.Item.Scale == 1.4 &&
            fixture.Item.Left == original.Left && fixture.Item.Top == original.Top && fixture.Timer.EndsAtUtc == Deadline,
            "Projection resize did not preserve saved position and the unrelated running deadline.");
        window.Refresh();
        Require(fixture.Platform.Attachments.Count == 1 && attachment.Input == input && attachment.Display == display &&
            ReferenceEquals(frame, window.SnapshotSurface), "Committed resize or refresh replaced the interactive sources.");

        var saved = fixture.Controller.Items.ToArray(); var saves = fixture.Saves;
        window.Hide();
        Require(!window.IsVisible && !attachment.DesiredVisible && fixture.Controller.Items.SequenceEqual(saved) && fixture.Saves == saves,
            "Hiding a projection changed enabled choices, scale, position or countdown state.");
        window.Reveal();
        Require(window.IsVisible && attachment.DesiredVisible && fixture.Platform.Attachments.Count == 1 &&
            fixture.Controller.Items.SequenceEqual(saved) && fixture.Timer.EndsAtUtc == Deadline,
            "Revealing a hidden projection recreated sources or changed persisted widget/timer state.");
        CheckNativeSources(fixture);
        Require(fixture.Source.Reads == 0 && fixture.AudioSource.Reads == 0 && fixture.AudioSource.Activations == 0,
            "Disabled projection timers sampled host status or activated audio capture.");
    }

    private static void CheckSpectrumSkinProjection()
    {
        foreach (var skin in new[] { AudioSpectrumSkins.ClassicBars, AudioSpectrumSkins.SilverSilk })
        {
            using var fixture = new Fixture(DesktopWidgetKind.AudioSpectrum, spectrumSkin: skin);
            var window = fixture.Window; window.Show();
            var attachment = fixture.Platform.OnlyAttachment;
            var input = attachment.Input; var display = attachment.Display;
            var frame = window.SnapshotSurface;
            var face = Descendants<AudioSpectrumWidgetFace>(frame).Single();
            var displayRoot = Root<Rectangle>(display);
            var brush = (VisualBrush)displayRoot.Fill;
            var measured = Enumerable.Range(0, AudioSpectrumProcessor.BandCount)
                .Select(index => index % 4 == 0 ? .9 : .25).ToArray();
            foreach (var scale in new[] { 1d, .65, 1.75 })
            {
                window.PreviewScale(scale);
                Require(Math.Abs(window.Width / window.Height - 2.25) < .0001 &&
                    Math.Abs(frame.ActualWidth - window.Width) < .001 && Math.Abs(frame.ActualHeight - window.Height) < .001,
                    "Spectrum projection did not lay out the full bounded surface at the requested proportional scale.");
                face.SetSpectrum(new(new double[AudioSpectrumProcessor.BandCount], true), null);
                var silent = CheckProjectedSpectrumPixels(displayRoot, frame, $"{skin}-scale-{scale:0.##}-silent");
                face.SetSpectrum(new(measured, false), null);
                var active = CheckProjectedSpectrumPixels(displayRoot, frame, $"{skin}-scale-{scale:0.##}-measured");
                Require(!silent.SequenceEqual(active), "Measured spectrum energy did not change the projected skin pixels.");
                Require(fixture.Platform.Attachments.Count == 1 && attachment.Input == input && attachment.Display == display &&
                    ReferenceEquals(brush.Visual, frame), "Spectrum refresh/resize replaced its actual live projection tree.");
            }
            var saved = fixture.Controller.Items.ToArray();
            window.Hide();
            Require(!window.IsVisible && !attachment.DesiredVisible, "Hiding a spectrum retained desired projection visibility.");
            window.SetSettingsOpen(true); Arrange(frame, window.Width, window.Height);
            Require(brush.Visual is null && ReferenceEquals(window.Content, frame) &&
                ById<ListBox>(frame, "WidgetSpectrumSkin").SelectedItem is not null,
                "Spectrum parameters did not release the original tree and retain a selected skin.");
            ById<TextBox>(frame, "WidgetTitle").Text = "取消的频谱参数";
            window.SetSettingsOpen(false); window.Reveal();
            Require(window.IsVisible && attachment.DesiredVisible && fixture.Controller.Items.SequenceEqual(saved) && fixture.Saves == 0 &&
                fixture.Platform.Attachments.Count == 1 && ReferenceEquals(brush.Visual, frame) && window.Content is null,
                "Closing cancelled spectrum parameters failed to restore the original projected tree or changed saved state.");
            face.SetSpectrum(new(measured, false), null);
            _ = CheckProjectedSpectrumPixels(Root<Rectangle>(display), frame, skin + "-settings-return");
            CheckNativeSources(fixture);
            Require(fixture.AudioSource.Reads == 0 && fixture.AudioSource.Activations == 0,
                "Spectrum projection checks started actual audio sampling instead of using bounded fixture levels.");
        }
    }

    private static byte[] CheckProjectedSpectrumPixels(FrameworkElement display, FrameworkElement frame, string label)
    {
        // Physical HWND sizes round up at the input DPI. The display viewport can therefore
        // be a fraction of a DIP wider than the logical frame; compare the same mapped viewport.
        var projection = Render(display); var original = RenderSpectrumReference(frame, display.RenderSize);
        Require(projection.PixelWidth == original.PixelWidth && projection.PixelHeight == original.PixelHeight,
            "Spectrum display projection and interactive frame have different raster dimensions.");
        var actual = Pixels(projection); var expected = Pixels(original);
        Require(actual.Where((_, index) => index % 4 == 3).Count(alpha => alpha > 2) > 20,
            "The visible spectrum skin became entirely transparent in its live display projection.");
        var differences = actual.Select((value, index) => Math.Abs(value - expected[index])).ToArray();
        if (differences.Any(difference => difference > 2))
        {
            var index = Array.IndexOf(differences, differences.Max());
            var x = index / 4 % projection.PixelWidth; var y = index / 4 / projection.PixelWidth;
            var directory = Path.GetFullPath("work/desktop-checks/projection-spectrum-diff");
            Directory.CreateDirectory(directory);
            SavePng(projection, Path.Combine(directory, label + "-projection.png"));
            SavePng(original, Path.Combine(directory, label + "-reference.png"));
            SavePng(Render(frame), Path.Combine(directory, label + "-frame.png"));
            File.WriteAllText(Path.Combine(directory, label + ".json"), JsonSerializer.Serialize(new
            {
                Label = label, MaximumDifference = differences.Max(), DifferentChannels = differences.Count(difference => difference > 2),
                X = x, Y = y, Channel = index % 4, Actual = Pixel(projection, x, y).ToString(), Expected = Pixel(original, x, y).ToString(),
                DisplaySize = display.RenderSize.ToString(), FrameSize = frame.RenderSize.ToString(),
                DisplayDpiX = VisualTreeHelper.GetDpi(display).DpiScaleX, DisplayDpiY = VisualTreeHelper.GetDpi(display).DpiScaleY,
                FrameDpiX = VisualTreeHelper.GetDpi(frame).DpiScaleX, FrameDpiY = VisualTreeHelper.GetDpi(frame).DpiScaleY
            }, new JsonSerializerOptions { WriteIndented = true }));
            throw new InvalidOperationException($"The spectrum display projection lost or faded pixels from its interactive frame ({label}; max={differences.Max()}, channels={differences.Count(difference => difference > 2)}, x={x}, y={y}, channel={index % 4}). See {directory}.");
        }
        Require(Pixel(projection, 0, 0).A == 0 && Pixel(projection, projection.PixelWidth - 1, projection.PixelHeight - 1).A == 0,
            "Spectrum desktop projection did not preserve its transparent clipped corners.");
        return actual;
    }

    private static RenderTargetBitmap RenderSpectrumReference(FrameworkElement frame, Size viewport)
    {
        frame.UpdateLayout();
        var dpi = VisualTreeHelper.GetDpi(frame);
        Require(viewport.Width >= frame.ActualWidth - .001 && viewport.Width - frame.ActualWidth < 1 / dpi.DpiScaleX + .001 &&
            viewport.Height >= frame.ActualHeight - .001 && viewport.Height - frame.ActualHeight < 1 / dpi.DpiScaleY + .001,
            "The spectrum projection viewport exceeded the single physical pixel allowed for DPI rounding.");
        var visual = new DrawingVisual();
        using (var drawing = visual.RenderOpen())
            drawing.DrawRectangle(new VisualBrush(frame)
            {
                ViewboxUnits = BrushMappingMode.Absolute, Viewbox = new Rect(frame.RenderSize), Stretch = Stretch.Fill
            }, null, new Rect(viewport));
        var image = new RenderTargetBitmap((int)Math.Ceiling(viewport.Width), (int)Math.Ceiling(viewport.Height), 96, 96, PixelFormats.Pbgra32);
        image.Render(visual); return image;
    }

    private static void SavePng(BitmapSource image, string path)
    {
        var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(image));
        using var stream = File.Create(path); encoder.Save(stream);
    }

    private static void CheckSettingsHandoff(DesktopWidgetKind kind)
    {
        using var fixture = new Fixture(kind); var window = fixture.Window;
        window.Show(); var attachment = fixture.Platform.OnlyAttachment;
        var inputRoot = Root<Grid>(attachment.Input); var inputContent = (Border)inputRoot.Children[0];
        var brush = (VisualBrush)Root<Rectangle>(attachment.Display).Fill;
        var frame = window.SnapshotSurface; var original = fixture.Item;
        window.Hide(); // Logical suppression prevents the settings path from showing a top-level native window.
        window.SetSettingsOpen(true); Arrange(frame, window.Width, window.Height);
        Require(window.IsSettingsOpen && !window.IsVisible && ReferenceEquals(window.Content, frame) &&
            inputContent.Child is null && brush.Visual is null && !attachment.DesiredVisible,
            "Opening hidden settings did not release the same frame from both desktop projections.");
        Require(PresentationSource.FromVisual(frame) is null && new WindowInteropHelper(window).Handle == 0,
            "Hidden settings created or showed a real top-level widget window.");
        ById<TextBox>(frame, "WidgetTitle").Text = "取消的桌面草稿";
        window.SetSettingsOpen(false);
        Require(!window.IsSettingsOpen && window.Content is null && ReferenceEquals(inputContent.Child, frame) &&
            ReferenceEquals(brush.Visual, frame) && ReferenceEquals(PresentationSource.FromVisual(frame), HwndSource.FromHwnd(attachment.Input)) &&
            fixture.Item == original && fixture.Saves == 0,
            "Cancelling settings lost the single input tree, replaced its source or persisted the draft.");

        window.SetSettingsOpen(true); Arrange(frame, window.Width, window.Height);
        ById<TextBox>(frame, "WidgetTitle").Text = "保存后的桌面名称";
        Require(Complete(window.SaveSettingsAsync()) && !window.IsSettingsOpen && fixture.Item.Title == "保存后的桌面名称" &&
            fixture.Item.TargetDate == original.TargetDate && fixture.Item.Scale == original.Scale &&
            fixture.Item.Left == original.Left && fixture.Item.Top == original.Top && fixture.Timer.EndsAtUtc == Deadline && fixture.Saves == 1,
            "Saving desktop settings changed saved geometry/date or the running timer deadline.");
        Require(ReferenceEquals(inputContent.Child, frame) && ReferenceEquals(brush.Visual, frame) && window.Content is null,
            "Successful settings save did not remount the original frame and live brush.");

        fixture.FailPersistence = true;
        window.SetSettingsOpen(true); Arrange(frame, window.Width, window.Height);
        ById<TextBox>(frame, "WidgetTitle").Text = "保存失败后保留的草稿";
        Require(!Complete(window.SaveSettingsAsync()) && window.IsSettingsOpen &&
            ById<TextBox>(frame, "WidgetTitle").Text == "保存失败后保留的草稿" &&
            fixture.Item.Title == "保存后的桌面名称" && fixture.Saves == 1 &&
            ReferenceEquals(window.Content, frame) && inputContent.Child is null && brush.Visual is null,
            "Failed persistence closed the editor, discarded its draft or remounted the tree prematurely.");
        window.SetSettingsOpen(false); window.Reveal();
        Require(fixture.Platform.Attachments.Count == 1 && ReferenceEquals(inputContent.Child, frame) && ReferenceEquals(brush.Visual, frame),
            "Recovering from settings failure replaced its sources or interactive frame.");
        CheckNativeSources(fixture);
    }

    private static void CheckPreopenedSettings(DesktopWidgetKind kind)
    {
        using var fixture = new Fixture(kind);
        var window = fixture.Window; var frame = window.SnapshotSurface;
        window.SetSettingsOpen(true);
        Arrange(frame, window.Width, window.Height);
        Require(window.IsSettingsOpen && !window.IsVisible && fixture.Platform.Attachments.Count == 0 &&
            ReferenceEquals(window.Content, frame) && new WindowInteropHelper(window).Handle == 0,
            "Preparing settings before first activation created a native surface or detached its editable frame.");
        ById<TextBox>(frame, "WidgetTitle").Text = "首次显示之前的草稿";
        using var keySource = new HwndSource(new HwndSourceParameters("Nebula hidden projection key source")
            { Width = 1, Height = 1, WindowStyle = 0 });
        frame.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, keySource, 0, Key.Escape)
            { RoutedEvent = Keyboard.PreviewKeyDownEvent });
        Require(!window.IsSettingsOpen && !window.IsVisible && fixture.Saves == 0 && fixture.Item.Title == "投影组件" &&
            new WindowInteropHelper(window).Handle == 0 && !IsWindowVisible(keySource.Handle),
            "Escape on the actual frame failed to cancel preopened settings without showing or persisting them.");
        window.Show();
        Require(ReferenceEquals(((Border)Root<Grid>(fixture.Platform.OnlyAttachment.Input).Children[0]).Child, frame) &&
            ReferenceEquals(((VisualBrush)Root<Rectangle>(fixture.Platform.OnlyAttachment.Display).Fill).Visual, frame),
            "The first ordinary activation after cancelling preopened settings lost the editable frame or projection.");
        CheckNativeSources(fixture);
    }

    private static void CheckShowFailure(DesktopWidgetKind kind)
    {
        using var fixture = new Fixture(kind);
        fixture.Platform.FailNextShow = true;
        var original = fixture.Controller.Items.ToArray();
        try
        {
            fixture.Window.Show();
            throw new InvalidOperationException("The fixture did not reject the native show operation.");
        }
        catch (IOException exception) when (exception.Message == "fixture desktop show failure") { }
        Require(!fixture.Window.IsVisible && fixture.Platform.Attachments.All(attachment => !attachment.DesiredVisible) &&
            fixture.Controller.Items.SequenceEqual(original) && fixture.Saves == 0 && fixture.Source.Reads == 0,
            "A failed native show retained logical visibility, enabled input, changed data or started sampling.");
        fixture.Window.Reveal();
        Require(fixture.Window.IsVisible && fixture.Platform.Attachments.Last().DesiredVisible &&
            fixture.Controller.Items.SequenceEqual(original) && fixture.Saves == 0,
            "A failed first activation could not be retried with its original data intact.");
        CheckNativeSources(fixture);
    }

    private static void CheckReleaseOnlyResize(DesktopWidgetKind kind)
    {
        Point? pointer = new(1000, 500);
        using var fixture = new Fixture(kind, () => pointer);
        var window = fixture.Window; window.Show();
        var item = fixture.Item;
        var grip = ById<Thumb>(window.SnapshotSurface, "WidgetResizeGrip");
        var width = window.Width / item.Scale; var height = window.Height / item.Scale;
        grip.RaiseEvent(new DragStartedEventArgs(10, 10) { RoutedEvent = Thumb.DragStartedEvent });
        Require(window.CurrentScale == item.Scale && fixture.Saves == 0,
            "Beginning a resize altered scale or persisted before any pointer movement.");
        pointer = new(1000 + width * .3, 500 + height * .3);
        // A short drag can reach release before WPF dispatches any DragDelta event.
        grip.RaiseEvent(new DragCompletedEventArgs(0, 0, false) { RoutedEvent = Thumb.DragCompletedEvent });
        Complete(window.CompleteResizeGestureAsync(false));
        Require(Math.Abs(fixture.Item.Scale - 1.4) < .0001 && Math.Abs(window.CurrentScale - 1.4) < .0001 &&
            fixture.Saves == 1 && fixture.Item.Left == item.Left && fixture.Item.Top == item.Top &&
            fixture.Timer.EndsAtUtc == Deadline,
            "A release-only resize lost its final pointer movement, saved repeatedly, or changed position/deadline.");
        grip.RaiseEvent(new DragCompletedEventArgs(0, 0, false) { RoutedEvent = Thumb.DragCompletedEvent });
        Require(fixture.Saves == 1 && Math.Abs(fixture.Item.Scale - 1.4) < .0001,
            "A duplicate release persisted the quick resize a second time.");
        CheckNativeSources(fixture);
    }

    private static void CheckDisposalAndInvalidation(DesktopWidgetKind kind)
    {
        using var fixture = new Fixture(kind); fixture.Window.Show();
        var attachment = fixture.Platform.OnlyAttachment;
        var inputSource = HwndSource.FromHwnd(attachment.Input)!; var displaySource = HwndSource.FromHwnd(attachment.Display)!;
        var frame = fixture.Window.SnapshotSurface; var brush = (VisualBrush)Root<Rectangle>(attachment.Display).Fill;
        var releasedBeforeInputDisposed = false; var releasedBeforeDisplayDisposed = false;
        inputSource.Disposed += (_, _) => releasedBeforeInputDisposed = frame.Parent is null && brush.Visual is null;
        displaySource.Disposed += (_, _) => releasedBeforeDisplayDisposed = frame.Parent is null && brush.Visual is null;
        attachment.Alive = false;
        Require(fixture.Window.IsClosed, "A lost desktop attachment was not exposed to host recovery.");

        fixture.Window.Dispose(); fixture.Window.Dispose();

        Require(attachment.Disposals == 1 && attachment.SourcesAliveAtDispose &&
            !IsWindow(attachment.Input) && !IsWindow(attachment.Display) && inputSource.IsDisposed && displaySource.IsDisposed,
            "Desktop disposal destroyed borrowed sources before releasing the attachment, or retained an owned source.");
        Require(releasedBeforeInputDisposed && releasedBeforeDisplayDisposed && frame.Parent is null && brush.Visual is null,
            "An HwndSource was destroyed before the live brush and frame parent were released.");
        Require(fixture.Window.IsClosed && fixture.Platform.ParentSources.All(source => IsWindow(source.Handle) && !IsWindowVisible(source.Handle)),
            "Disposal destroyed a borrowed parent or left the logical widget alive.");
    }

    private static void CheckNativeSources(Fixture fixture)
    {
        var attachment = fixture.Platform.OnlyAttachment;
        foreach (var (window, parent, disabled) in new[]
        {
            (attachment.Input, fixture.Platform.Targets.InputParent, false),
            (attachment.Display, fixture.Platform.Targets.DisplayParent, true)
        })
        {
            var style = GetWindowLongPtr(window, -16).ToInt64(); var extended = GetWindowLongPtr(window, -20).ToInt64();
            _ = GetWindowThreadProcessId(window, out var process);
            Require(IsWindow(window) && process == Environment.ProcessId && GetParent(window) == parent &&
                (style & 0x40000000L) != 0 && (style & 0x80000000L) == 0 && (style & 0x10000000L) == 0 &&
                ((style & 0x08000000L) != 0) == disabled && (extended & 0x08000080L) == 0x08000080L && !IsWindowVisible(window),
                "Projection sources must remain owned, hidden child windows with no activation and only the display disabled.");
        }
        Require(!((Window)fixture.Window).IsVisible && new WindowInteropHelper(fixture.Window).Handle == 0 &&
            fixture.Platform.ParentSources.All(source => !IsWindowVisible(source.Handle)),
            "Projection verification showed a top-level/parent window.");
    }

    private sealed class Fixture : IDisposable
    {
        private readonly string _id;
        public Platform Platform { get; } = new();
        public Presentation Presentation { get; } = new();
        public NeverSource Source { get; } = new();
        public NeverAudioSource AudioSource { get; } = new();
        public NeverAiUsageSource AiUsageSource { get; } = new();
        public DesktopWidgetController Controller { get; }
        public DesktopWidgetWindow Window { get; }
        public int Saves;
        public bool FailPersistence;
        public DesktopWidget Item => Controller.Items.Single(item => item.Id == _id);
        public DesktopWidget Timer => Controller.Items.Single(item => item.Id == "projection-running-timer");
        public Fixture(DesktopWidgetKind kind, Func<Point?>? resizePointer = null, string spectrumSkin = AudioSpectrumSkins.ClassicBars)
        {
            _id = "projection-" + kind;
            var scripts = new LuaWidgetScriptEngine();
            var item = new DesktopWidget { Id = _id, Kind = kind, Title = "投影组件", Left = 120, Top = 140, Scale = 1.1,
                TargetDate = kind == DesktopWidgetKind.Date ? new DateOnly(2026, 11, 1) : null,
                AudioSpectrumSkinId = spectrumSkin };
            var timer = new DesktopWidget { Id = "projection-running-timer", Kind = DesktopWidgetKind.Timer, EndsAtUtc = Deadline };
            Controller = new([item, timer], _ =>
            {
                if (FailPersistence) throw new IOException("fixture desktop settings persistence failure");
                Saves++; return Task.CompletedTask;
            }, scripts);
            Window = new(Controller, _id, enableTimer: false, systemStatusSource: Source, systemStatusScript: scripts,
                resizePointer: resizePointer ?? (() => null), resizeDpi: () => new(1, 1), windowPresentation: Presentation, desktopPlatform: Platform,
                audioSpectrumSource: AudioSource, audioSpectrumScript: scripts, aiUsageSource: AiUsageSource, aiUsageScript: scripts);
        }
        public void Dispose() { Window.Dispose(); Platform.Dispose(); }
    }

    private sealed class Platform : IWidgetDesktopPlatform, IDisposable
    {
        public HwndSource[] ParentSources { get; } =
        [
            new(new HwndSourceParameters("Nebula hidden display parent fixture") { Width = 1, Height = 1, WindowStyle = 0 }),
            new(new HwndSourceParameters("Nebula hidden input parent fixture") { Width = 1, Height = 1, WindowStyle = 0 })
        ];
        public WidgetDesktopTargets Targets => new(ParentSources[0].Handle, ParentSources[0].Handle, ParentSources[1].Handle);
        public List<Attachment> Attachments { get; } = [];
        public bool FailNextShow;
        public int TargetRequests;
        public Attachment OnlyAttachment => Attachments.Single();
        public WidgetDesktopTargets GetTargets() { TargetRequests++; return Targets; }
        public IWidgetDesktopAttachment Attach(nint inputWindow, nint displayWindow, WidgetDesktopTargets targets)
        {
            Require(targets == Targets && GetParent(inputWindow) == targets.InputParent && GetParent(displayWindow) == targets.DisplayParent,
                "Projection attached sources to the wrong fixture parents.");
            var attachment = new Attachment(inputWindow, displayWindow) { FailNextShow = FailNextShow };
            FailNextShow = false; Attachments.Add(attachment); return attachment;
        }
        public void Dispose() { foreach (var source in ParentSources) source.Dispose(); }
    }

    private sealed class Attachment(nint input, nint display) : IWidgetDesktopAttachment
    {
        public nint Input { get; } = input;
        public nint Display { get; } = display;
        public bool Alive = true, DesiredVisible, SourcesAliveAtDispose;
        public bool FailNextShow;
        public int Disposals, Refreshes;
        public List<WidgetDesktopBounds> Bounds { get; } = [];
        public bool IsAlive => Alive && Disposals == 0;
        public event Action<string>? Failed { add { } remove { } }
        public void SetBounds(WidgetDesktopBounds bounds) => Bounds.Add(bounds);
        public void SetVisible(bool visible)
        {
            DesiredVisible = visible;
            if (visible && FailNextShow) { FailNextShow = false; throw new IOException("fixture desktop show failure"); }
        }
        public void RefreshDesktop() => Refreshes++;
        public void Dispose()
        {
            Disposals++; DesiredVisible = false;
            SourcesAliveAtDispose = IsWindow(Input) && IsWindow(Display) && HwndSource.FromHwnd(Input) is not null && HwndSource.FromHwnd(Display) is not null;
        }
    }

    private sealed class Presentation : IWidgetWindowPresentation
    {
        public int Applies;
        public List<WidgetWindowPresentation> States { get; } = [];
        public void Apply(nint window, WidgetWindowPresentation presentation) { Applies++; States.Add(presentation); }
        public bool IsDragModifierDown() => false;
    }

    private sealed class NeverSource : ISystemStatusSource
    {
        public int Reads;
        public void Reset() { }
        public SystemStatusSnapshot Sample() { Reads++; throw new InvalidOperationException("Projection checks must not sample the host."); }
    }

    private sealed class NeverAudioSource : IAudioSpectrumSource
    {
        public int Reads, Activations;
        public void SetActive(bool active)
        {
            if (!active) return;
            Activations++;
            throw new InvalidOperationException("Projection checks must not activate output audio capture.");
        }
        public AudioSpectrumSamples Read()
        {
            Reads++;
            throw new InvalidOperationException("Projection checks must not read output audio.");
        }
        public void Dispose() { }
    }

    private sealed class NeverAiUsageSource : IAiUsageSource
    {
        public int Calls;
        public Task<AiUsageSnapshot> ReadAsync(AiUsageWidgetSettings settings, CancellationToken cancellationToken = default)
        {
            Calls++;
            throw new InvalidOperationException("Projection checks must not query live AI usage.");
        }
        public void Dispose() { }
    }

    private static T Root<T>(nint handle) where T : Visual => HwndSource.FromHwnd(handle)?.RootVisual as T ??
        throw new InvalidOperationException("A projection source has the wrong root visual: " + typeof(T).Name);
    private static T ById<T>(DependencyObject root, string id) where T : DependencyObject =>
        Descendants<T>(root).Single(element => AutomationProperties.GetAutomationId(element) == id);
    private static IEnumerable<T> Descendants<T>(DependencyObject root) where T : DependencyObject
    {
        if (root is T item) yield return item;
        for (var index = 0; index < VisualTreeHelper.GetChildrenCount(root); index++)
            foreach (var child in Descendants<T>(VisualTreeHelper.GetChild(root, index))) yield return child;
    }
    private static void Arrange(FrameworkElement element, double width, double height)
    {
        // A visual detached from an HwndSource remains layout-suspended until it acquires a new source.
        // Real settings use the shown editor; checks give the same tree a temporary hidden layout island.
        using var source = new HwndSource(new HwndSourceParameters("Nebula hidden settings layout fixture")
            { Width = (int)Math.Ceiling(width), Height = (int)Math.Ceiling(height), WindowStyle = 0 });
        source.RootVisual = element;
        element.Measure(new(width, height)); element.Arrange(new(0, 0, width, height)); element.UpdateLayout();
        source.RootVisual = null;
        Require(!IsWindowVisible(source.Handle), "The settings layout fixture showed a native window.");
    }
    private static RenderTargetBitmap Render(FrameworkElement element)
    {
        element.UpdateLayout();
        var image = new RenderTargetBitmap((int)Math.Ceiling(element.ActualWidth), (int)Math.Ceiling(element.ActualHeight), 96, 96, PixelFormats.Pbgra32);
        image.Render(element); return image;
    }
    private static byte[] Pixels(BitmapSource image)
    { var pixels = new byte[image.PixelWidth * image.PixelHeight * 4]; image.CopyPixels(pixels, image.PixelWidth * 4, 0); return pixels; }
    private static Color Pixel(BitmapSource image, int x, int y)
    {
        var pixel = new byte[4]; image.CopyPixels(new Int32Rect(x, y, 1, 1), pixel, 4, 0);
        return Color.FromArgb(pixel[3], pixel[2], pixel[1], pixel[0]);
    }
    private static bool Near(Color actual, Color expected) => Math.Abs(actual.A - expected.A) <= 1 && Math.Abs(actual.R - expected.R) <= 1 &&
        Math.Abs(actual.G - expected.G) <= 1 && Math.Abs(actual.B - expected.B) <= 1;
    private static bool Complete(Task<bool> task)
    {
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (!task.IsCompleted && DateTime.UtcNow < deadline)
        {
            var frame = new DispatcherFrame();
            Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() => frame.Continue = false));
            Dispatcher.PushFrame(frame);
        }
        Require(task.IsCompleted, "Desktop projection fixture persistence timed out."); return task.GetAwaiter().GetResult();
    }
    private static void Require(bool condition, string message) { if (!condition) throw new InvalidOperationException(message); }
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool IsWindow(nint window);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool IsWindowVisible(nint window);
    [DllImport("user32.dll")] private static extern nint GetParent(nint window);
    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")] private static extern nint GetWindowLongPtr(nint window, int index);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(nint window, out uint process);
    [DllImport("user32.dll")] private static extern uint GetDpiForWindow(nint window);
}

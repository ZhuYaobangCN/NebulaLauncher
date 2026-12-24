using System.Text.Json;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using NebulaLauncher.App.Widgets;
using NebulaLauncher.Application.Widgets;
using NebulaLauncher.Core.Models;
using NebulaLauncher.Infrastructure.Windows.Widgets;

namespace NebulaLauncher.DesktopChecks;

internal static class AudioSpectrumSkinChecks
{
    private static readonly DateTimeOffset Deadline = new(2026, 11, 1, 12, 0, 0, TimeSpan.Zero);

    internal static void Run(string output)
    {
        var previous = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));
        try
        {
            CheckParameterChoicesAndConcurrentState();
            CheckWindowSaveCancelAndFailure(output);
            CheckUnknownSelectionPreservation();
            CheckMeasuredSilkGeometry();
        }
        finally { SynchronizationContext.SetSynchronizationContext(previous); }
        Console.WriteLine("PASS: spectrum skin choices use the real parameter list, save/cancel/failure retain draft ownership, missing skins preserve their identities, silver silk has a transparent unmarked surface and hover-only controls, classic bars retain their background, and switching preserves geometry/deadlines/unknown fields; off-screen with no audio or native windows.");
    }

    private static void CheckParameterChoicesAndConcurrentState()
    {
        var item = Spectrum();
        var parameters = new WidgetParameterControl(item);
        Arrange(parameters, 320, 340);
        var list = ById<ListBox>(parameters, "WidgetSpectrumSkin");
        Require(list.Items.Count == AudioSpectrumSkins.All.Count && Name(list.SelectedItem!) == "银白丝线",
            "The skin parameter omitted its built-in choices or did not select the saved default.");
        Select(list, "经典细柱");
        Require(parameters.TryGetDraft(item, out var changed) && changed.AudioSpectrumSkinId == AudioSpectrumSkins.ClassicBars &&
            item.AudioSpectrumSkinId == AudioSpectrumSkins.SilverSilk, "Selecting a skin changed saved state or produced the wrong draft.");

        var unknown = item with { AudioSpectrumSkinId = "future-skin" };
        var editor = new WidgetParameterControl(unknown);
        Arrange(editor, 320, 340);
        var unavailable = ById<ListBox>(editor, "WidgetSpectrumSkin");
        Require(unavailable.Items.Count == AudioSpectrumSkins.All.Count + 1 && Name(unavailable.SelectedItem!).Contains("保留选择"),
            "An unavailable saved skin was silently replaced in the parameter list.");
        var latest = unknown with { AudioSpectrumSkinId = AudioSpectrumSkins.ClassicBars, Left = -620, Top = 300, Scale = 1.6 };
        ById<TextBox>(editor, "WidgetTitle").Text = "只改名称";
        Require(editor.TryGetDraft(latest, out var renamed) && renamed.AudioSpectrumSkinId == latest.AudioSpectrumSkinId &&
            renamed.Left == latest.Left && renamed.Top == latest.Top && renamed.Scale == latest.Scale,
            "An unchanged original skin choice overwrote a newer committed selection or geometry.");
        Select(unavailable, "银白丝线");
        Require(editor.TryGetDraft(latest, out var explicitChoice) && explicitChoice.AudioSpectrumSkinId == AudioSpectrumSkins.SilverSilk,
            "An explicit replacement could not select an available skin.");
    }

    private static void CheckMeasuredSilkGeometry()
    {
        var silent = new double[32];
        var active = Enumerable.Range(0, 32).Select(index => index % 3 == 0 ? 1d : .15).ToArray();
        var invalid = Enumerable.Range(0, 32).Select(index => index % 2 == 0 ? double.NaN : double.PositiveInfinity).ToArray();
        foreach (var size in new[] { new Size(320, 85), new Size(64, 16), new Size(.5, .5) })
        foreach (var values in new[] { silent, active, invalid })
        for (var layer = 0; layer < 7; layer++)
        {
            var points = AudioSpectrumSkinVisual.BuildSilkPoints(values, size, layer);
            Require(points.Count == 34 && points.All(point => double.IsFinite(point.X) && double.IsFinite(point.Y) &&
                point.X >= 0 && point.X <= size.Width && point.Y >= 0 && point.Y <= size.Height),
                "Silk geometry escaped its actual viewport or retained non-finite samples.");
            var geometry = AudioSpectrumSkinVisual.BuildSilkGeometry(points, size);
            Require(geometry.IsFrozen && geometry.Bounds.Left >= -.001 && geometry.Bounds.Right <= size.Width + .001 &&
                geometry.Bounds.Top >= -.001 && geometry.Bounds.Bottom <= size.Height + .001,
                "Silk Bezier controls created unbounded geometry or unfreezable drawing resources.");
            if (ReferenceEquals(values, silent) || ReferenceEquals(values, invalid))
                Require(points.All(point => Math.Abs(point.Y - size.Height / 2) < .0001), "Silent/invalid input created synthetic idle waves.");
        }
        var low = new double[32]; low[3] = 1;
        var high = new double[32]; high[25] = 1;
        Require(!AudioSpectrumSkinVisual.BuildSilkPoints(low, new(320, 85), 3)
            .SequenceEqual(AudioSpectrumSkinVisual.BuildSilkPoints(high, new(320, 85), 3)),
            "Different measured frequency bands rendered the same decorative waveform.");
    }

    private static void CheckWindowSaveCancelAndFailure(string output)
    {
        using var fixture = new Fixture(Spectrum());
        var window = fixture.Window; var frame = (WidgetFrame)window.SnapshotSurface;
        var face = Descendants<AudioSpectrumWidgetFace>(frame).Single();
        var bars = ById<AudioSpectrumBars>(frame, "AudioSpectrumBars");
        Arrange(frame, window.Width, window.Height);
        Require(face.IsTransparentSkin && bars.EffectiveSkinId == AudioSpectrumSkins.SilverSilk &&
            frame.Background is SolidColorBrush { Color.A: 0 } && !frame.ShowCornerMarks,
            "Silver silk still paints the shared panel background or corner marks.");
        var header = face.SettingsButton.Parent as Grid;
        Require(header is { Visibility: Visibility.Hidden }, "Transparent silk exposes permanent title/action chrome while idle.");
        face.SetInteractionVisible(true);
        Require(header!.Visibility == Visibility.Visible && face.SettingsButton.IsEnabled && face.CloseButton.IsEnabled,
            "Silk actions are not reachable when interaction chrome is requested.");
        face.SetInteractionVisible(false);
        var idle = Capture(frame);
        Require(Pixel(idle, idle.PixelWidth / 2, 6).A == 0 && Pixel(idle, 6, idle.PixelHeight / 2).A == 0,
            "The silk surface contains a residual opaque panel in empty regions.");
        face.SetSpectrum(new(Levels(), false), null);
        Capture(frame, Path.Combine(output, "widget-spectrum-skin-silver.png"));

        var original = fixture.Item; var timer = fixture.Timer;
        window.SetSettingsOpen(true); Arrange(frame, window.Width, window.Height);
        Require(frame.Background is SolidColorBrush { Color.A: > 200 } && window.IsSettingsOpen,
            "Skin parameters did not retain a readable interactive editor surface.");
        var selection = ById<ListBox>(frame, "WidgetSpectrumSkin");
        Select(selection, "经典细柱"); ById<TextBox>(frame, "WidgetTitle").Text = "取消的草稿";
        Require(fixture.Item == original && fixture.Saves == 0, "An unsaved skin selection changed storage.");
        window.SetSettingsOpen(false); Arrange(frame, window.Width, window.Height);
        Require(fixture.Item == original && fixture.Saves == 0 && face.IsTransparentSkin &&
            frame.Background is SolidColorBrush { Color.A: 0 } && !frame.ShowCornerMarks,
            "Cancelling skin selection persisted the draft or left the editor background behind.");

        window.SetSettingsOpen(true); Arrange(frame, window.Width, window.Height);
        Select(ById<ListBox>(frame, "WidgetSpectrumSkin"), "经典细柱");
        ById<TextBox>(frame, "WidgetTitle").Text = "我的频谱";
        Require(Complete(window.SaveSettingsAsync()) && !window.IsSettingsOpen && fixture.Saves == 1 &&
            fixture.Item.AudioSpectrumSkinId == AudioSpectrumSkins.ClassicBars && fixture.Item.Title == "我的频谱",
            "Saving an explicit skin selection did not publish the selected built-in skin.");
        Arrange(frame, window.Width, window.Height);
        Require(!face.IsTransparentSkin && bars.EffectiveSkinId == AudioSpectrumSkins.ClassicBars &&
            frame.Background is SolidColorBrush { Color.A: > 0 and < 160 } && frame.ShowCornerMarks,
            "Classic bars lost their own panel styling when switching from transparent silk.");
        Require(fixture.Item.Left == original.Left && fixture.Item.Top == original.Top && fixture.Item.Scale == original.Scale &&
            fixture.Timer == timer && fixture.Timer.EndsAtUtc == Deadline &&
            fixture.Item.AdditionalData!["futureWidget"].GetProperty("keep").GetBoolean(),
            "Skin save changed geometry, a running timer deadline or future customization data.");
        face.SetSpectrum(new(Levels(), false), null);
        Capture(frame, Path.Combine(output, "widget-spectrum-skin-classic.png"));

        fixture.FailPersistence = true;
        window.SetSettingsOpen(true); Arrange(frame, window.Width, window.Height);
        selection = ById<ListBox>(frame, "WidgetSpectrumSkin");
        Select(selection, "银白丝线"); ById<TextBox>(frame, "WidgetTitle").Text = "失败后保留";
        Require(!Complete(window.SaveSettingsAsync()) && window.IsSettingsOpen && fixture.Saves == 1 &&
            fixture.Item.AudioSpectrumSkinId == AudioSpectrumSkins.ClassicBars && Name(selection.SelectedItem!) == "银白丝线" &&
            ById<TextBox>(frame, "WidgetTitle").Text == "失败后保留",
            "Skin save failure discarded the selection or title draft, or changed the committed skin.");
        Capture(frame, Path.Combine(output, "widget-spectrum-skin-save-failure.png"));
        fixture.FailPersistence = false;
        Require(Complete(window.SaveSettingsAsync()) && !window.IsSettingsOpen && fixture.Saves == 2 &&
            fixture.Item.AudioSpectrumSkinId == AudioSpectrumSkins.SilverSilk && fixture.Item.Title == "失败后保留",
            "Retrying the same editable skin draft failed after persistence recovered.");
        Require(!window.IsVisible && new WindowInteropHelper(window).Handle == 0 && fixture.Source.Reads == 0 && fixture.Source.Activations == 0,
            "Skin editing checks created a native window or started reading real audio.");
    }

    private static void CheckUnknownSelectionPreservation()
    {
        foreach (var skin in new string?[] { "future-skin-v9", null, "" })
        {
            using var fixture = new Fixture(Spectrum() with { AudioSpectrumSkinId = skin });
            var window = fixture.Window; var frame = window.SnapshotSurface;
            var bars = ById<AudioSpectrumBars>(frame, "AudioSpectrumBars");
            Require(bars.EffectiveSkinId == AudioSpectrumSkins.SilverSilk && fixture.Item.AudioSpectrumSkinId == skin,
                "Unknown skin rendering failed to use a fallback without changing its saved identity.");
            window.SetSettingsOpen(true); Arrange(frame, window.Width, window.Height);
            var list = ById<ListBox>(frame, "WidgetSpectrumSkin");
            Require(Name(list.SelectedItem!).Contains("保留选择"), "An unknown skin does not explain that its choice is preserved.");
            ById<TextBox>(frame, "WidgetTitle").Text = "改名保留原皮肤";
            Require(Complete(window.SaveSettingsAsync()) && fixture.Saves == 1 && fixture.Item.AudioSpectrumSkinId == skin,
                "Saving another parameter erased an unknown saved skin identity.");
            window.SetSettingsOpen(true); Arrange(frame, window.Width, window.Height);
            Select(ById<ListBox>(frame, "WidgetSpectrumSkin"), "经典细柱");
            Require(Complete(window.SaveSettingsAsync()) && fixture.Saves == 2 && fixture.Item.AudioSpectrumSkinId == AudioSpectrumSkins.ClassicBars,
                "An unavailable skin could not be explicitly replaced with an installed one.");
        }
    }

    private sealed class Fixture : IDisposable
    {
        internal int Saves;
        internal bool FailPersistence;
        internal NeverAudio Source { get; } = new();
        internal DesktopWidgetController Controller { get; }
        internal DesktopWidgetWindow Window { get; }
        internal DesktopWidget Item => Controller.ModuleItem(DesktopWidgetKind.AudioSpectrum)!;
        internal DesktopWidget Timer => Controller.Items.Single(item => item.Id == "skin-running-timer");
        internal Fixture(DesktopWidget item)
        {
            var scripts = new LuaWidgetScriptEngine();
            Controller = new([item, new DesktopWidget { Id = "skin-running-timer", Kind = DesktopWidgetKind.Timer, Title = "计时", EndsAtUtc = Deadline }], _ =>
            { if (FailPersistence) throw new IOException("fixture skin persistence failure"); Saves++; return Task.CompletedTask; }, scripts);
            Window = new(Controller, item.Id, enableTimer: false, audioSpectrumSource: Source, audioSpectrumScript: scripts);
        }
        public void Dispose() => Window.Dispose();
    }
    private sealed class NeverAudio : IAudioSpectrumSource
    {
        internal int Reads, Activations;
        public void SetActive(bool active) { if (active) { Activations++; throw new InvalidOperationException("Skin checks must not capture audio."); } }
        public AudioSpectrumSamples Read() { Reads++; throw new InvalidOperationException("Skin checks must not read audio."); }
        public void Dispose() { }
    }
    private static DesktopWidget Spectrum() => new()
    {
        Id = "spectrum-skin", Kind = DesktopWidgetKind.AudioSpectrum, Title = "音频频谱", Left = -360, Top = 240, Scale = 1,
        AdditionalData = new() { ["futureWidget"] = JsonDocument.Parse("{\"keep\":true}").RootElement.Clone() }
    };
    private static IReadOnlyList<double> Levels() => Array.AsReadOnly(Enumerable.Range(0, 32)
        .Select(index => .08 + .75 * Math.Exp(-Math.Pow((index - 10) / 4d, 2)) + .12 * Math.Exp(-Math.Pow((index - 24) / 3d, 2))).ToArray());
    private static void Select(ListBox list, string name) => list.SelectedItem = list.Items.Cast<object>().Single(item => Name(item) == name);
    private static string Name(object item) => item.GetType().GetProperty("Name")?.GetValue(item) as string ?? throw new InvalidOperationException("Skin choice lacks a display name.");
    private static T ById<T>(DependencyObject root, string id) where T : DependencyObject => Descendants<T>(root).Single(element => AutomationProperties.GetAutomationId(element) == id);
    private static IEnumerable<T> Descendants<T>(DependencyObject root) where T : DependencyObject
    { if (root is T item) yield return item; for (var index = 0; index < VisualTreeHelper.GetChildrenCount(root); index++) foreach (var child in Descendants<T>(VisualTreeHelper.GetChild(root, index))) yield return child; }
    private static void Arrange(FrameworkElement element, double width, double height)
    { element.Measure(new(width, height)); element.Arrange(new(0, 0, width, height)); element.UpdateLayout(); }
    private static BitmapSource Capture(FrameworkElement element, string? path = null)
    {
        element.UpdateLayout();
        var image = new RenderTargetBitmap((int)Math.Ceiling(element.ActualWidth), (int)Math.Ceiling(element.ActualHeight), 96, 96, PixelFormats.Pbgra32);
        image.Render(element);
        if (path is not null) { var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(image)); using var output = File.Create(path); encoder.Save(output); }
        return image;
    }
    private static Color Pixel(BitmapSource image, int x, int y)
    { var value = new byte[4]; image.CopyPixels(new Int32Rect(x, y, 1, 1), value, 4, 0); return Color.FromArgb(value[3], value[2], value[1], value[0]); }
    private static bool Complete(Task<bool> task)
    {
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (!task.IsCompleted && DateTime.UtcNow < deadline)
        {
            var frame = new DispatcherFrame();
            Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() => frame.Continue = false));
            Dispatcher.PushFrame(frame);
        }
        Require(task.IsCompleted, "Skin fixture persistence timed out."); return task.GetAwaiter().GetResult();
    }
    private static void Require(bool condition, string message) { if (!condition) throw new InvalidOperationException(message); }
}

using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using NebulaLauncher.App;
using NebulaLauncher.App.Plugins;
using NebulaLauncher.App.ViewModels;
using NebulaLauncher.App.Widgets;
using NebulaLauncher.Application.Catalog;
using NebulaLauncher.Application.Contracts;
using NebulaLauncher.Application.Plugins;
using NebulaLauncher.Application.Widgets;
using NebulaLauncher.Core.Interaction;
using NebulaLauncher.Core.Layout;
using NebulaLauncher.Core.Models;
using NebulaLauncher.Core.Plugins;
using NebulaLauncher.Infrastructure.Windows.Plugins;

namespace NebulaLauncher.DesktopChecks;

internal static class ExternalPluginChecks
{
    internal static void Run(string output)
    {
        var previous = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));
        try
        {
            var repoRoot = FindRepoRoot();
            var pluginDir = Path.Combine(repoRoot, "plugins", "ai-usage");
            var tempRoot = Path.Combine(output, ".external-plugin-fixture-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempRoot);
            try
            {
                CheckLazyRuntimeAndAssemblyUi(output, tempRoot, pluginDir);
                CheckDeclarativeFaceAndSettingsVisuals(output, tempRoot, pluginDir);
            }
            finally
            {
                try { Directory.Delete(tempRoot, recursive: true); } catch { }
            }
        }
        finally { SynchronizationContext.SetSynchronizationContext(previous); }
        Console.WriteLine("PASS: external plugin engine lazy materialization/disposal, zero-reinstall component assembly UI (auto-hiding legacy replaced card), declarative HUD card and auto-generated settings visuals; off-screen fixtures only.");
    }

    private static void CheckLazyRuntimeAndAssemblyUi(string output, string tempRoot, string pluginDir)
    {
        var store = new WindowsExternalPluginStore(tempRoot);
        var installed = store.ImportPackage(pluginDir);

        var externalController = new ExternalPluginController(store, [], _ => Task.CompletedTask);
        var hostCreated = 0;
        var hostDisposed = 0;
        using var lazyRuntime = new LazyExternalPluginRuntime(
            externalController,
            () =>
            {
                hostCreated++;
                var host = new ExternalPluginDesktopHost(externalController, _ => new StubSurface(), subscribeDisplayChanges: false);
                return (host, new CallbackDisposable(() => hostDisposed++));
            },
            _ => { });
        lazyRuntime.Start();
        Require(!lazyRuntime.IsMaterialized && hostCreated == 0,
            "LazyExternalPluginRuntime materialized eagerly while zero external plugins were enabled.");

        var widgetController = new DesktopWidgetController([], _ => Task.CompletedTask, new DummyWidgetScriptEngine());
        var model = new MainViewModel(DemoCatalog.Create(), new(), new HoneycombLayoutEngine(), new NoLaunch(), isDemo: true);
        var window = new MainWindow(model, new NoPointer(), animationsEnabled: false);
        try
        {
            var permissionPrompted = false;
            window.ConfigureWidgets(
                widgetController,
                externalPlugins: externalController,
                confirmPermissions: manifest => { permissionPrompted = manifest.Id == "ai-usage"; return true; },
                confirmUninstall: _ => true);

            model.Open();
            model.OpenWidgetLibrary();
            Arrange(window.SnapshotSurface, 1280, 800);

            var library = (WidgetLibraryControl)((ContentControl)window.FindName("WidgetLibraryContent")).Content;
            var legacyAiCard = ById<FrameworkElement>(library, "WidgetCardAiUsage");
            Require(legacyAiCard.Visibility == Visibility.Collapsed,
                "Legacy built-in AiUsage card should auto-hide when external ai-usage plugin replaces it.");

            var toggleButton = ById<Button>(library, "ExternalPluginToggle_ai-usage");
            Require(Equals(toggleButton.Content, "启用"), "External ai-usage toggle did not start disabled.");
            Capture(window.SnapshotSurface, 1280, 800, Path.Combine(output, "external-plugin-library.png"));

            toggleButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            PumpUntil(() => externalController.IsEnabled(installed.Manifest.Id) && !externalController.IsSaving,
                "Enabling external ai-usage plugin did not complete.");
            Require(permissionPrompted, "Enabling external plugin with permissions did not prompt for confirmation.");

            lazyRuntime.Synchronize();
            Require(lazyRuntime.IsMaterialized && hostCreated == 1,
                "LazyExternalPluginRuntime did not materialize when external plugin was enabled.");

            // Disable external plugin -> lazy runtime must immediately release host & resources.
            ById<Button>(library, "ExternalPluginToggle_ai-usage").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            PumpUntil(() => !externalController.IsEnabled(installed.Manifest.Id) && !externalController.IsSaving,
                "Disabling external ai-usage plugin did not complete.");
            lazyRuntime.Synchronize();
            Require(!lazyRuntime.IsMaterialized && hostDisposed == 1,
                "LazyExternalPluginRuntime did not release resources when last external plugin was disabled.");
        }
        finally { window.Quit(); }
    }

    private static void CheckDeclarativeFaceAndSettingsVisuals(string output, string tempRoot, string pluginDir)
    {
        var store = new WindowsExternalPluginStore(tempRoot);
        var installed = store.Discover().Plugins.FirstOrDefault(p => p.Manifest.Id == "ai-usage") ?? store.ImportPackage(pluginDir);

        var face = new ExternalPluginWidgetFace(installed.Manifest);
        var display = new PluginCardDisplay(
            "AI 额度监控",
            [
                new("GEMINI · 5H 额度", "53%", "", "3h 34m 后重置", Progress: 0.526, Warning: false),
                new("GEMINI · 周额度", "70%", "", "23h 13m 后重置", Progress: 0.698, Warning: false)
            ],
            "刚刚更新 · 每 15 分钟");
        face.Render(display, busy: false);

        var cardFrame = new WidgetFrame
        {
            Width = installed.Manifest.DefaultWidth,
            Height = installed.Manifest.DefaultHeight,
            Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#A8101A22")),
            Child = face
        };
        Capture(cardFrame, (int)installed.Manifest.DefaultWidth, (int)installed.Manifest.DefaultHeight,
            Path.Combine(output, "external-plugin-ai-usage-face.png"));

        var withDeepSeek = new PluginCardDisplay(
            "AI 额度监控",
            [
                new("GEMINI · 5H 额度", "53%", "", "3h 34m 后重置", Progress: 0.526, Warning: false),
                new("GEMINI · 周额度", "70%", "", "23h 13m 后重置", Progress: 0.698, Warning: false),
                new("DEEPSEEK", "¥48.50", "赠送 ¥8.50 · 充值 ¥40.00", "可用", Progress: null, Warning: false)
            ],
            "刚刚更新 · 每 15 分钟");
        face.Render(withDeepSeek, busy: false);
        Capture(cardFrame, (int)installed.Manifest.DefaultWidth, (int)installed.Manifest.DefaultHeight,
            Path.Combine(output, "external-plugin-ai-usage-face-3sec.png"));

        var state = ExternalPluginController.CreateDefaultState(installed, isVisible: true, approved: true);
        var secrets = new StubProtector();
        var reloaded = false;
        var settings = new ExternalPluginParameterControl(installed.Manifest, state, secrets, () => reloaded = true);
        Require(settings.ReloadScriptButton is not null, "External plugin settings must expose a 1-click hot-reload button.");
        settings.ReloadScriptButton!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Require(reloaded, "Reload script button did not invoke callback.");

        var passwordBox = ById<PasswordBox>(settings, "PluginSetting_deepseek_api_key");
        passwordBox.Password = "sk-check-secret";
        Require(settings.TryGetDraft(state, out var draft), "Declarative parameter control rejected valid draft.");
        Require(draft.ProtectedSecrets.TryGetValue("deepseek_api_key", out var cipher) && cipher == "ENC:sk-check-secret",
            "Secret field did not encrypt via ISecretProtector.");

        var settingsFrame = new WidgetFrame
        {
            Width = 380,
            Height = 460,
            Padding = new(20),
            Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#EF101A22")),
            Child = new ScrollViewer { Content = settings, VerticalScrollBarVisibility = ScrollBarVisibility.Auto }
        };
        Capture(settingsFrame, 380, 460, Path.Combine(output, "external-plugin-ai-usage-settings.png"));
    }

    private static string FindRepoRoot()
    {
        foreach (var start in new[] { Path.GetDirectoryName(typeof(ExternalPluginChecks).Assembly.Location), AppContext.BaseDirectory, Environment.CurrentDirectory })
        {
            var dir = start;
            for (var i = 0; i < 8 && !string.IsNullOrEmpty(dir); i++)
            {
                if (File.Exists(Path.Combine(dir, "NebulaLauncher.slnx"))) return dir;
                dir = Path.GetDirectoryName(dir);
            }
        }
        throw new DirectoryNotFoundException("Could not locate NebulaLauncher repo root.");
    }

    private static T ById<T>(DependencyObject root, string id) where T : DependencyObject =>
        Descendants<T>(root).FirstOrDefault(e => AutomationProperties.GetAutomationId(e) == id)
        ?? throw new InvalidOperationException($"Missing element with AutomationId '{id}'.");

    private static IEnumerable<T> Descendants<T>(DependencyObject parent) where T : DependencyObject
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            if (child is T found) yield return found;
            foreach (var d in Descendants<T>(child)) yield return d;
        }
    }

    private static void Arrange(FrameworkElement surface, double width, double height)
    {
        surface.Measure(new Size(width, height));
        surface.Arrange(new Rect(0, 0, width, height));
        surface.UpdateLayout();
    }

    private static void Capture(FrameworkElement surface, int width, int height, string path)
    {
        Arrange(surface, width, height);
        var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(surface);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        using var stream = File.Create(path);
        encoder.Save(stream);
    }

    private static void PumpUntil(Func<bool> predicate, string failure)
    {
        var deadline = Environment.TickCount64 + 4000;
        while (!predicate())
        {
            if (Environment.TickCount64 > deadline) throw new InvalidOperationException(failure);
            Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.Background);
            Thread.Sleep(10);
        }
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    private sealed class StubProtector : ISecretProtector
    {
        public string Protect(string plaintext) => "ENC:" + plaintext;
        public string Unprotect(string protectedText) => protectedText.Replace("ENC:", "", StringComparison.Ordinal);
    }

    private sealed class StubSurface : IWidgetDesktopSurface
    {
        public bool IsVisible { get; private set; }
        public void Show() => IsVisible = true;
        public void Hide() => IsVisible = false;
        public void Refresh() { }
        public void RecheckPosition() { }
        public void Dispose() => IsVisible = false;
    }

    private sealed class CallbackDisposable(Action onDispose) : IDisposable
    {
        public void Dispose() => onDispose();
    }

    private sealed class DummyWidgetScriptEngine : IWidgetScriptEngine
    {
        public WidgetDisplay Render(DesktopWidget widget, DateTimeOffset now, DateOnly today) => new("00:00", "", 0, false);
        public DesktopWidget Apply(DesktopWidget widget, string action, DateTimeOffset now) => widget;
    }

    private sealed class NoLaunch : IApplicationLauncher
    {
        public void Launch(LauncherItem item) { }
    }

    private sealed class NoPointer : IPointerController
    {
        public bool MoveTo(int x, int y) => true;
    }
}

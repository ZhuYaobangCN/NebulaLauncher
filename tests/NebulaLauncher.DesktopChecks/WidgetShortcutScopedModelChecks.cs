using System.Text.Json;
using System.Windows.Threading;
using NebulaLauncher.App.ViewModels;
using NebulaLauncher.Application.Catalog;
using NebulaLauncher.Application.Contracts;
using NebulaLauncher.Core.Layout;
using NebulaLauncher.Core.Models;

namespace NebulaLauncher.DesktopChecks;

internal static class WidgetShortcutScopedModelChecks
{
    internal static void Run()
    {
        CheckIndependentDraftAndUnknownFields();
        CheckSpectrumDraftIsolation();
        CheckAiUsageDraftIsolation();
        CheckClearAndUnlockRetention();
        CheckConflictAndPersistenceRollback();
        CheckPendingSaveAndClosedPanel();
        CheckScopeAndValidation();
        Console.WriteLine("PASS: independent widget shortcut persistence ignores unrelated global drafts, rebases only its own field, preserves unknown JSON and unlock, validates conflicts, rolls back failed saves and completes closed-panel saves without reopening; fixtures only.");
    }

    private static void CheckIndependentDraftAndUnknownFields()
    {
        var originalTimer = Key(0x77) with { AdditionalData = Extension("FutureTimer", "{\"keep\":true}") };
        var settings = new LauncherSettings
        {
            TimerWidgetHotkey = originalTimer,
            AdditionalData = Extension("FutureSettings", "[1,2,3]")
        };
        var model = Model(settings);
        var captured = new List<ShortcutConfiguration>();
        model.SaveShortcutSettings = proposal => { captured.Add(proposal); return Task.CompletedTask; };
        Require(model.SetShortcutDraft("launcher", Key(0x73)) && model.SetShortcutDraft("date-widget", Key(0x74)) &&
            model.SetShortcutDraft("timer-widget", Key(0x75)), "Unrelated global drafts could not be prepared.");
        Require(model.GetWidgetShortcut("timer-widget").Gesture == originalTimer, "Scoped editor reads the unfinished global draft.");
        CompleteSuccess(model.ApplyWidgetShortcutAsync("timer-widget", Key(0x79)));
        Require(captured.Count == 1 && captured[0].Launcher == settings.Hotkey && captured[0].DateWidget is null,
            "Saving a widget silently applied unrelated global drafts.");
        Require(model.Settings.Hotkey == settings.Hotkey && model.Settings.DateWidgetHotkey is null &&
            model.Settings.TimerWidgetHotkey?.VirtualKey == 0x79, "Scoped save patched unrelated persisted fields.");
        Require(model.ShortcutRows.Single(row => row.Id == "launcher").Gesture?.VirtualKey == 0x73 &&
            model.ShortcutRows.Single(row => row.Id == "date-widget").Gesture?.VirtualKey == 0x74 &&
            model.ShortcutRows.Single(row => row.Id == "timer-widget").Gesture?.VirtualKey == 0x79,
            "Scoped success discarded another draft or left its old widget draft ready to overwrite the save.");
        Require(model.Settings.TimerWidgetHotkey!.AdditionalData!["FutureTimer"].GetProperty("keep").GetBoolean() &&
            model.Settings.AdditionalData!["FutureSettings"].GetArrayLength() == 3, "Scoped replacement discarded unknown JSON fields.");
        CompleteSuccess(model.ApplyShortcutDraftsAsync());
        Require(model.Settings.Hotkey.VirtualKey == 0x73 && model.Settings.DateWidgetHotkey?.VirtualKey == 0x74 &&
            model.Settings.TimerWidgetHotkey?.VirtualKey == 0x79, "Later general apply overwrote a successfully saved widget or lost pending fields.");
    }

    private static void CheckClearAndUnlockRetention()
    {
        var model = Model(new()
        {
            TimerWidgetHotkey = Key(0x77), DateWidgetHotkey = Key(0x78), SystemStatusWidgetHotkey = Key(0x79), AudioSpectrumWidgetHotkey = Key(0x7D), AiUsageWidgetHotkey = Key(0x7E),
            ScreenLockHotkey = HotkeyGesture.ScreenLock with { AdditionalData = Extension("FutureUnlock", "true") }
        });
        var unlock = model.Settings.ScreenLockHotkey; var flip = model.Settings.ScreenFlipHotkey;
        foreach (var id in new[] { "timer-widget", "date-widget", "system-status-widget", "audio-spectrum-widget", "ai-usage-widget", "flip", "lock" })
        {
            CompleteSuccess(model.ApplyWidgetShortcutAsync(id, null));
            Require(model.GetWidgetShortcut(id).Gesture is null, "Cleared widget still exposes an activation binding: " + id);
        }
        Require(model.Settings.ScreenFlipEnabled && model.Settings.ScreenLockEnabled && model.Settings.ScreenFlipHotkey == flip &&
            model.Settings.ScreenLockHotkey == unlock && !model.Settings.ScreenLockHotkeyEnabled && !model.Settings.ScreenFlipHotkeyEnabled,
            "Clearing activation disabled the helper, erased a retained gesture, or removed the unlock binding.");
        Require(model.SetShortcutDraft("flip", Key(0x7A)), "Separate flip gesture draft could not be prepared.");
        CompleteSuccess(model.ApplyWidgetShortcutAsync("flip", null));
        Require(model.Settings.ScreenFlipHotkey == flip && !model.Settings.ScreenFlipHotkeyEnabled,
            "Clearing flip activation persisted its unfinished gesture draft.");
        CompleteSuccess(model.ApplyWidgetShortcutAsync("lock", Key(0x7B)));
        Require(model.Settings.ScreenLockHotkeyEnabled && model.Settings.ScreenLockHotkey.VirtualKey == 0x7B &&
            model.Settings.ScreenLockHotkey.AdditionalData!["FutureUnlock"].GetBoolean() &&
            model.ShortcutRows.Single(row => row.Id == "lock-unlock").Gesture == model.Settings.ScreenLockHotkey,
            "A replacement lock activation did not synchronize its mandatory unlock gesture or preserve metadata.");
        Require(model.SetShortcutDraft("lock-unlock", Key(0x7C)), "Separate unlock draft could not be prepared.");
        CompleteSuccess(model.ApplyWidgetShortcutAsync("lock", null));
        Require(model.Settings.ScreenLockHotkey.VirtualKey == 0x7B && !model.Settings.ScreenLockHotkeyEnabled &&
            model.ShortcutRows.Single(row => row.Id == "lock-unlock").Gesture?.VirtualKey == 0x7C,
            "Clearing lock activation discarded a separate pending unlock draft.");
        CompleteSuccess(model.ApplyShortcutDraftsAsync());
        Require(!model.Settings.ScreenLockHotkeyEnabled && model.Settings.ScreenLockHotkey.VirtualKey == 0x7C &&
            !model.Settings.ScreenFlipHotkeyEnabled && model.Settings.ScreenFlipHotkey.VirtualKey == 0x7A,
            "Applying retained gesture drafts re-enabled cleared activation or lost the pending flip gesture.");
    }

    private static void CheckSpectrumDraftIsolation()
    {
        var original = Key(0x7B) with { AdditionalData = Extension("FutureSpectrum", "{\"keep\":true}") };
        var settings = new LauncherSettings { AudioSpectrumWidgetHotkey = original, SystemStatusWidgetHotkey = Key(0x7A) };
        var model = Model(settings);
        Require(model.SetShortcutDraft("launcher", Key(0x73)) && model.SetShortcutDraft("timer-widget", Key(0x74)) &&
            model.SetShortcutDraft("audio-spectrum-widget", Key(0x75)), "Spectrum draft preparation failed.");
        CompleteSuccess(model.ApplyWidgetShortcutAsync("audio-spectrum-widget", Key(0x7C)));
        Require(model.Settings.Hotkey == settings.Hotkey && model.Settings.TimerWidgetHotkey is null &&
            model.Settings.SystemStatusWidgetHotkey == settings.SystemStatusWidgetHotkey &&
            model.Settings.AudioSpectrumWidgetHotkey?.VirtualKey == 0x7C &&
            model.Settings.AudioSpectrumWidgetHotkey.AdditionalData!["FutureSpectrum"].GetProperty("keep").GetBoolean(),
            "Spectrum scoped save changed sibling settings or discarded future metadata.");
        Require(model.ShortcutRows.Single(row => row.Id == "launcher").Gesture?.VirtualKey == 0x73 &&
            model.ShortcutRows.Single(row => row.Id == "timer-widget").Gesture?.VirtualKey == 0x74 &&
            model.ShortcutRows.Single(row => row.Id == "audio-spectrum-widget").Gesture?.VirtualKey == 0x7C,
            "Spectrum save discarded unrelated drafts or left a stale spectrum draft.");
        CompleteSuccess(model.ApplyShortcutDraftsAsync());
        Require(model.Settings.AudioSpectrumWidgetHotkey?.VirtualKey == 0x7C && model.Settings.Hotkey.VirtualKey == 0x73 &&
            model.Settings.TimerWidgetHotkey?.VirtualKey == 0x74, "General apply overwrote the saved spectrum key.");
        CompleteSuccess(model.ApplyWidgetShortcutAsync("audio-spectrum-widget", null));
        Require(model.Settings.AudioSpectrumWidgetHotkey is null, "Clearing spectrum did not persist an empty binding.");
    }

    private static void CheckAiUsageDraftIsolation()
    {
        var original = Key(0x7B) with { AdditionalData = Extension("FutureAiUsage", "{\"keep\":true}") };
        var settings = new LauncherSettings { AiUsageWidgetHotkey = original, SystemStatusWidgetHotkey = Key(0x7A) };
        var model = Model(settings);
        Require(model.SetShortcutDraft("launcher", Key(0x73)) && model.SetShortcutDraft("timer-widget", Key(0x74)) &&
            model.SetShortcutDraft("ai-usage-widget", Key(0x75)), "AI usage draft preparation failed.");
        CompleteSuccess(model.ApplyWidgetShortcutAsync("ai-usage-widget", Key(0x7C)));
        Require(model.Settings.Hotkey == settings.Hotkey && model.Settings.TimerWidgetHotkey is null &&
            model.Settings.SystemStatusWidgetHotkey == settings.SystemStatusWidgetHotkey &&
            model.Settings.AiUsageWidgetHotkey?.VirtualKey == 0x7C &&
            model.Settings.AiUsageWidgetHotkey.AdditionalData!["FutureAiUsage"].GetProperty("keep").GetBoolean(),
            "AI usage scoped save changed sibling settings or discarded future metadata.");
        Require(model.ShortcutRows.Single(row => row.Id == "launcher").Gesture?.VirtualKey == 0x73 &&
            model.ShortcutRows.Single(row => row.Id == "timer-widget").Gesture?.VirtualKey == 0x74 &&
            model.ShortcutRows.Single(row => row.Id == "ai-usage-widget").Gesture?.VirtualKey == 0x7C,
            "AI usage save discarded unrelated drafts or left a stale draft.");
        CompleteSuccess(model.ApplyShortcutDraftsAsync());
        Require(model.Settings.AiUsageWidgetHotkey?.VirtualKey == 0x7C && model.Settings.Hotkey.VirtualKey == 0x73 &&
            model.Settings.TimerWidgetHotkey?.VirtualKey == 0x74, "General apply overwrote the saved AI usage key.");
        CompleteSuccess(model.ApplyWidgetShortcutAsync("ai-usage-widget", null));
        Require(model.Settings.AiUsageWidgetHotkey is null, "Clearing AI usage did not persist an empty binding.");
    }

    private static void CheckConflictAndPersistenceRollback()
    {
        var model = Model(new() { TimerWidgetHotkey = Key(0x77), DateWidgetHotkey = Key(0x78) });
        var calls = new List<ShortcutConfiguration>(); var saves = 0;
        model.ApplyShortcutBindings = proposed => { calls.Add(proposed); return new(true); };
        model.SaveShortcutSettings = _ => { saves++; return Task.FromException(new IOException("fixture scoped save failure")); };
        CompleteFailure(model.ApplyWidgetShortcutAsync("timer-widget", Key(0x78)));
        Require(calls.Count == 0 && saves == 0 && model.Settings.TimerWidgetHotkey?.VirtualKey == 0x77,
            "A scoped global-key conflict reached native mutation or storage.");
        CompleteFailure(model.ApplyWidgetShortcutAsync("timer-widget", Key(0x79)));
        Require(calls.Count == 2 && calls[0].TimerWidget?.VirtualKey == 0x79 && calls[1].TimerWidget?.VirtualKey == 0x77 &&
            model.Settings.TimerWidgetHotkey?.VirtualKey == 0x77 && model.ShortcutStatus.Contains("原绑定已恢复"),
            "Failed widget persistence did not restore its native binding and preserve persisted state.");
        model.SaveShortcutSettings = _ => Task.CompletedTask;
        model.ApplyShortcutBindings = _ => new(false, "fixture native conflict");
        CompleteFailure(model.ApplyWidgetShortcutAsync("system-status-widget", Key(0x7A)));
        Require(model.Settings.SystemStatusWidgetHotkey is null && model.ShortcutStatus.Contains("fixture native conflict"),
            "A native registration failure reported a successful scoped save.");
    }

    private static void CheckPendingSaveAndClosedPanel()
    {
        var model = Model(new());
        var pending = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        model.SaveShortcutSettings = _ => pending.Task;
        var first = model.ApplyWidgetShortcutAsync("system-status-widget", Key(0x7C));
        Require(model.IsSavingShortcuts && model.IsSavingLayout && !model.CanApplyShortcuts && model.Settings.SystemStatusWidgetHotkey is null,
            "Scoped save published before persistence or allowed another save.");
        CompleteFailure(model.ApplyWidgetShortcutAsync("timer-widget", Key(0x7D)));
        model.CloseWidgetLibrary();
        pending.SetResult(); CompleteSuccess(first);
        Require(!model.IsWidgetLibraryOpen && !model.IsSettingsOpen && !model.IsSavingShortcuts && !model.IsSavingLayout &&
            model.Settings.SystemStatusWidgetHotkey?.VirtualKey == 0x7C && model.Settings.TimerWidgetHotkey is null,
            "Late scoped completion reopened a closed panel, lost committed data or stranded busy state.");
        CompleteFailure(model.ApplyWidgetShortcutAsync("timer-widget", Key(0x7D)));
    }

    private static void CheckScopeAndValidation()
    {
        var model = Model(new());
        var mutations = 0;
        model.ApplyShortcutBindings = _ => { mutations++; return new(true); };
        foreach (var id in new[] { "launcher", "lock-unlock", "Activate", "unknown" })
            CompleteFailure(model.ApplyWidgetShortcutAsync(id, null));
        CompleteFailure(model.ApplyWidgetShortcutAsync("timer-widget", new(0, 0x41)));
        Require(mutations == 0 && model.Settings.ScreenLockHotkey == HotkeyGesture.ScreenLock,
            "Scoped editor accepted a non-widget target or bypassed reserved-key validation.");
    }

    private static MainViewModel Model(LauncherSettings settings)
    {
        var model = new MainViewModel(DemoCatalog.Create(), settings, new HoneycombLayoutEngine(), new NeverLaunch(), true);
        model.Open(); Require(model.OpenWidgetLibrary(), "Widget library could not open for scoped model fixture.");
        return model;
    }
    private static HotkeyGesture Key(uint code) => new(HotkeyModifiers.Control | HotkeyModifiers.Alt, code);
    private static Dictionary<string, JsonElement> Extension(string name, string json)
    { using var document = JsonDocument.Parse(json); return new() { [name] = document.RootElement.Clone() }; }
    private static void CompleteSuccess(Task<bool> task) { Complete(task); Require(task.Result, "Expected scoped save to succeed."); }
    private static void CompleteFailure(Task<bool> task) { Complete(task); Require(!task.Result, "Expected scoped save to fail."); }
    private static void Complete(Task task)
    {
        var timeout = DateTime.UtcNow.AddSeconds(5);
        while (!task.IsCompleted && DateTime.UtcNow < timeout) { Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle); Thread.Sleep(1); }
        Require(task.IsCompleted, "Scoped shortcut fixture timed out."); task.GetAwaiter().GetResult();
    }
    private static void Require(bool condition, string message) { if (!condition) throw new InvalidOperationException(message); }
    private sealed class NeverLaunch : IApplicationLauncher
    { public void Launch(LauncherItem item) => throw new InvalidOperationException("Scoped shortcut checks must not launch applications."); }
}

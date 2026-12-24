using System.Text.Json;
using NebulaLauncher.App.ViewModels;
using NebulaLauncher.Application.Contracts;
using NebulaLauncher.Application.Display;
using NebulaLauncher.Application.Settings;
using NebulaLauncher.Core.Layout;
using NebulaLauncher.Core.Models;
using NebulaLauncher.Infrastructure.Windows.Interop;
using NebulaLauncher.Infrastructure.Windows.Persistence;

namespace NebulaLauncher.Tests;

public sealed class ShortcutCustomizationTests
{
    [Fact]
    public void OldSettingsRetainEveryDefaultShortcut()
    {
        var settings = JsonSerializer.Deserialize<LauncherSettings>("{}")!;
        var configuration = ShortcutConfiguration.From(settings); configuration.Validate();
        Assert.Equal(ShortcutConfiguration.Defaults, configuration);
        Assert.Equal(SceneShortcutCommand.Activate, settings.SceneShortcuts.Match(0x0D, 0));
        Assert.Null(settings.SceneShortcuts.Match(0x0D, HotkeyModifiers.Control));
    }

    [Theory]
    [InlineData((HotkeyModifiers)0, 0x41)]
    [InlineData(HotkeyModifiers.Shift, 0x41)]
    [InlineData((HotkeyModifiers)0, 0xBA)]
    [InlineData(HotkeyModifiers.Shift, 0xBA)]
    [InlineData((HotkeyModifiers)0, 0x1B)]
    [InlineData(HotkeyModifiers.Control | HotkeyModifiers.Alt, 0x20)]
    public void LocalCommandsCannotStealSearchSafetyOrGlobalCombinations(HotkeyModifiers modifiers, uint key)
    {
        var defaults = ShortcutConfiguration.Defaults;
        Assert.Throws<ArgumentException>(() => (defaults with { Scene = defaults.Scene with { Activate = new(modifiers, key) } }).Validate());
    }

    [Theory]
    [InlineData((HotkeyModifiers)0, 0x70)]
    [InlineData(HotkeyModifiers.Shift, 0x41)]
    [InlineData(HotkeyModifiers.Windows, 0x4C)]
    [InlineData(HotkeyModifiers.Control | HotkeyModifiers.Alt, 0x2E)]
    [InlineData(HotkeyModifiers.Control | HotkeyModifiers.Shift, 0x1B)]
    [InlineData((HotkeyModifiers)0, 0xBA)]
    [InlineData(HotkeyModifiers.Shift, 0xBA)]
    public void UnsafeGlobalCombinationsAreRejected(HotkeyModifiers modifiers, uint key)
    {
        Assert.Throws<ArgumentException>(() => (ShortcutConfiguration.Defaults with { ScreenLock = new(modifiers, key) }).Validate());
    }

    [Theory]
    [InlineData(HotkeyModifiers.Control)]
    [InlineData(HotkeyModifiers.Alt)]
    [InlineData(HotkeyModifiers.Windows)]
    [InlineData(HotkeyModifiers.Control | HotkeyModifiers.Shift)]
    public void ModifiedSemicolonCanBeConfiguredWithoutStealingSearch(HotkeyModifiers modifiers)
    {
        var gesture = new HotkeyGesture(modifiers, 0xBA);
        var current = ShortcutConfiguration.Defaults;
        var configuration = current with { Launcher = gesture, Scene = current.Scene with { Activate = new(HotkeyModifiers.Control | HotkeyModifiers.Alt, 0xBA) } };
        configuration.ValidateForUpdate(current);
        Assert.EndsWith(";", gesture.ToString());
        Assert.Equal(SceneShortcutCommand.Activate, configuration.Scene.Match(0xBA, HotkeyModifiers.Control | HotkeyModifiers.Alt));
        Assert.Null(configuration.Scene.Match(0xBA, 0));
        Assert.Null(configuration.Scene.Match(0xBA, HotkeyModifiers.Shift));
        var restored = JsonSerializer.Deserialize<LauncherSettings>(JsonSerializer.Serialize(configuration.Patch(new())))!;
        Assert.Equal(gesture, restored.Hotkey);
        Assert.Equal(configuration.Scene, restored.SceneShortcuts);
    }

    [Fact]
    public void DuplicateBindingsAreRejectedButExchangeIsValid()
    {
        var defaults = ShortcutConfiguration.Defaults;
        Assert.Throws<ArgumentException>(() => (defaults with { Launcher = defaults.ScreenFlip }).Validate());
        Assert.Throws<ArgumentException>(() => (defaults with { Scene = defaults.Scene with { Left = defaults.Scene.Right } }).Validate());
        (defaults with { Launcher = defaults.ScreenFlip, ScreenFlip = defaults.Launcher }).Validate();
        var changed = defaults.Scene with { Activate = new(HotkeyModifiers.Control, 0x0D) };
        Assert.Equal(SceneShortcutCommand.Activate, changed.Match(0x0D, HotkeyModifiers.Control));
        Assert.Null(changed.Match(0x0D, 0));
    }

    [Theory]
    [InlineData(0x31u, 0)]
    [InlineData(0x39u, 8)]
    [InlineData(0x30u, 9)]
    [InlineData(0x61u, 0)]
    [InlineData(0x69u, 8)]
    [InlineData(0x60u, 9)]
    public void RecentApplicationsReserveBothDigitKeyboardsWithoutModifiers(uint key, int index)
    {
        Assert.Equal(index, ShortcutConfiguration.RecentApplicationIndex(key, 0));
        foreach (var modifier in new[] { HotkeyModifiers.Control, HotkeyModifiers.Alt, HotkeyModifiers.Shift, HotkeyModifiers.Windows })
        {
            Assert.Null(ShortcutConfiguration.RecentApplicationIndex(key, modifier));
            (ShortcutConfiguration.Defaults with { Scene = ShortcutConfiguration.Defaults.Scene with { Activate = new(modifier, key) } }).Validate();
        }
        var legacy = ShortcutConfiguration.Defaults with { Scene = ShortcutConfiguration.Defaults.Scene with { Activate = new(0, key) } };
        Assert.Contains("最近使用", Assert.Throws<ArgumentException>(() => legacy.Validate()).Message);
        legacy.Validate(reserveRecentDigits: false);
        Assert.Equal(SceneShortcutCommand.Activate, legacy.Scene.Match(key, 0));
    }

    [Fact]
    public void LegacyDigitBindingsKeepUnknownDataWhenReadAndRegistered()
    {
        var settings = JsonSerializer.Deserialize<LauncherSettings>("""
            {"SceneShortcuts":{"Activate":{"Modifiers":0,"VirtualKey":49,"FutureGesture":{"value":7}},
             "FutureScene":"keep"},"FutureSettings":42}
            """)!;
        var configuration = ShortcutConfiguration.From(settings);
        configuration.Validate(reserveRecentDigits: false);
        Assert.Throws<ArgumentException>(() => configuration.Validate());
        var restored = JsonSerializer.Deserialize<LauncherSettings>(JsonSerializer.Serialize(configuration.Patch(settings)))!;
        Assert.Equal(49u, restored.SceneShortcuts.Activate.VirtualKey);
        Assert.Equal(7, restored.SceneShortcuts.Activate.AdditionalData!["FutureGesture"].GetProperty("value").GetInt32());
        Assert.Equal("keep", restored.SceneShortcuts.AdditionalData!["FutureScene"].GetString());
        Assert.Equal(42, restored.AdditionalData!["FutureSettings"].GetInt32());
        Assert.Null(ShortcutConfiguration.RecentApplicationIndex(0x41, 0));
    }

    [Fact]
    public async Task UnchangedLegacyDigitAllowsOtherShortcutUpdatesButNewDigitIsRejected()
    {
        var current = ShortcutConfiguration.Defaults with { Scene = ShortcutConfiguration.Defaults.Scene with { Activate = new(0, 0x31) } };
        var proposed = current with { Launcher = new(HotkeyModifiers.Control | HotkeyModifiers.Alt, 0x70) };
        proposed.ValidateForUpdate(current);
        var saves = 0;
        Assert.True((await ShortcutSettingsPolicy.ApplyAsync(current, proposed, _ => new(true), _ => { saves++; return Task.CompletedTask; })).Success);
        Assert.Equal(1, saves);
        Assert.Throws<ArgumentException>(() => (current with { Scene = current.Scene with { Activate = new(0, 0x32) } }).ValidateForUpdate(current));
        Assert.Throws<ArgumentException>(() => (current with { Scene = current.Scene with { Activate = new(0, 0x0D), Back = new(0, 0x31) } }).ValidateForUpdate(current));
        await Assert.ThrowsAsync<ArgumentException>(() => ShortcutSettingsPolicy.ApplyAsync(current,
            current with { Scene = current.Scene with { Activate = new(0, 0x61) } }, _ => new(true), _ => { saves++; return Task.CompletedTask; }));
        Assert.Equal(1, saves);

        var model = Model(current.Patch(new())); model.Open(); model.OpenSettings();
        model.ApplyShortcutBindings = _ => new(true); model.SaveShortcutSettings = _ => Task.CompletedTask;
        Assert.True(model.SetShortcutDraft("launcher", proposed.Launcher));
        Assert.True(await model.ApplyShortcutDraftsAsync());
        Assert.Equal(0x31u, model.Settings.SceneShortcuts.Activate.VirtualKey);
        Assert.Equal(proposed.Launcher, model.Settings.Hotkey);
    }

    [Theory]
    [InlineData(16u, 0x41u)]
    [InlineData(0u, 0x10u)]
    [InlineData(0u, 0u)]
    [InlineData(0u, 0xFFFFu)]
    public void InvalidNativeKeysAreRejected(uint modifiers, uint key) =>
        Assert.Throws<ArgumentException>(() => ShortcutConfiguration.ValidateGesture(new((HotkeyModifiers)modifiers, key)));

    [Fact]
    public void CustomizedUnlockChordUsesBothSidesOfModifiersAndExactMatch()
    {
        var gesture = new HotkeyGesture(HotkeyModifiers.Alt | HotkeyModifiers.Windows, 0x78);
        var filter = new ScreenLockInputFilter(unlockGesture: gesture);
        filter.Keyboard(0xA5, true); filter.Keyboard(0x5C, true);
        Assert.True(filter.Keyboard(0x78, true).RequestUnlock);
        Assert.False(filter.Keyboard(0x78, true).RequestUnlock);
        Assert.True(filter.SuppressDuringRelease(0x78, true));
        Assert.True(filter.SuppressDuringRelease(0x78, false));
        Assert.True(filter.SuppressDuringRelease(0xA5, false));
        Assert.True(filter.SuppressDuringRelease(0x5C, false));
        Assert.False(filter.HasBlockedKeys);
    }

    [Fact]
    public void DefaultChordCannotUnlockCustomizedFilterAndAdditionalModifierRejects()
    {
        var filter = new ScreenLockInputFilter(unlockGesture: new(HotkeyModifiers.Control | HotkeyModifiers.Alt, 0x70));
        filter.Keyboard(0xA2, true); filter.Keyboard(0xA0, true);
        Assert.False(filter.Keyboard(0x4C, true).RequestUnlock); filter.Keyboard(0x4C, false);
        filter.Keyboard(0xA4, true); Assert.False(filter.Keyboard(0x70, true).RequestUnlock);
        filter.Keyboard(0x70, false); filter.Keyboard(0xA0, false);
        Assert.True(filter.Keyboard(0x70, true).RequestUnlock);
    }

    [Fact]
    public void InitialCustomChordReleaseAndRepeatNeverUnlockOrLeak()
    {
        var gesture = new HotkeyGesture(HotkeyModifiers.Alt, 0x71);
        var filter = new ScreenLockInputFilter([0xA4, 0x71], gesture);
        Assert.False(filter.Keyboard(0x71, true).RequestUnlock);
        Assert.False(filter.Keyboard(0x71, true).ReportActivity);
        Assert.False(filter.Keyboard(0x71, false).Suppress);
        Assert.False(filter.Keyboard(0xA4, false).Suppress);
        filter.Keyboard(0xA4, true); Assert.True(filter.Keyboard(0x71, true).RequestUnlock);
    }

    [Fact]
    public async Task ConflictingApplyDoesNotWriteStorage()
    {
        var writes = 0;
        var result = await ShortcutSettingsPolicy.ApplyAsync(ShortcutConfiguration.Defaults, Changed(), _ => new(false, "fixture occupied"),
            _ => { writes++; return Task.CompletedTask; });
        Assert.False(result.Success); Assert.Equal(0, writes);
    }

    [Fact]
    public async Task PersistenceFailureRestoresNativeBindingsAndReportsRollbackFailure()
    {
        var calls = new List<ShortcutConfiguration>();
        var result = await ShortcutSettingsPolicy.ApplyAsync(ShortcutConfiguration.Defaults, Changed(), config =>
        { calls.Add(config); return new(true); }, _ => throw new IOException("fixture disk"));
        Assert.False(result.Success); Assert.True(result.RollbackSucceeded);
        Assert.Equal(new[] { Changed(), ShortcutConfiguration.Defaults }, calls);
        var failed = await ShortcutSettingsPolicy.ApplyAsync(ShortcutConfiguration.Defaults, Changed(), config =>
            config == ShortcutConfiguration.Defaults ? new(false, "fixture restore conflict") : new(true), _ => throw new IOException("fixture disk"));
        Assert.False(failed.RollbackSucceeded); Assert.Contains("恢复失败", failed.Error);
    }

    [Fact]
    public async Task ThrowingRollbackReportsBothFailuresInsteadOfLosingThePersistenceError()
    {
        var result = await ShortcutSettingsPolicy.ApplyAsync(ShortcutConfiguration.Defaults, Changed(), config =>
            config == ShortcutConfiguration.Defaults ? throw new IOException("fixture rollback exception") : new(true),
            _ => throw new IOException("fixture persistence exception"));
        Assert.False(result.Success); Assert.False(result.RollbackSucceeded);
        Assert.Contains("fixture persistence exception", result.Error);
        Assert.Contains("fixture rollback exception", result.Error);
    }

    [Fact]
    public void PartialUnlockConfigurationFailureRestoresThePreviousGuardAndHint()
    {
        var input = new ConfigurableInput(); var presentation = new ConfigurablePresentation();
        using var service = new ScreenLockService(input, presentation, new ShortcutUnlockVerifier());
        Assert.True(service.TryConfigureShortcut(HotkeyGesture.ScreenLock, out _));
        presentation.Reject = Changed().Launcher;
        Assert.False(service.TryConfigureShortcut(Changed().Launcher, out var error));
        Assert.Equal(HotkeyGesture.ScreenLock, input.Gesture); Assert.Equal(HotkeyGesture.ScreenLock, presentation.Gesture);
        Assert.Contains("已恢复", error);
        var locked = service.Lock(); Assert.True(locked.Success); Assert.Contains(HotkeyGesture.ScreenLock.ToString(), locked.Message);
    }

    [Fact]
    public void FailedUnlockConfigurationRollbackDisablesLockingUntilBothComponentsRecover()
    {
        var input = new ConfigurableInput(); var presentation = new ConfigurablePresentation();
        using var service = new ScreenLockService(input, presentation, new ShortcutUnlockVerifier());
        Assert.True(service.TryConfigureShortcut(HotkeyGesture.ScreenLock, out _));
        input.Reject = HotkeyGesture.ScreenLock; presentation.Reject = Changed().Launcher;
        Assert.False(service.TryConfigureShortcut(Changed().Launcher, out var error)); Assert.Contains("已停用", error);
        Assert.False(service.Lock().Success); Assert.Equal(0, input.Engagements);
        input.Reject = null; presentation.Reject = null;
        Assert.True(service.TryConfigureShortcut(HotkeyGesture.ScreenLock, out _));
        Assert.True(service.Lock().Success); Assert.Equal(1, input.Engagements);
    }

    [Fact]
    public async Task ViewModelAppliesOnlyShortcutFieldsAndPreservesNestedUnknownData()
    {
        var settings = JsonSerializer.Deserialize<LauncherSettings>("""
            {"Hotkey":{"Modifiers":3,"VirtualKey":32,"FutureGesture":{"value":42}},
             "SceneShortcuts":{"Activate":{"Modifiers":0,"VirtualKey":13,"FutureLocal":"keep"},"FutureScene":true},
             "FutureSettings":{"nested":"keep"},"TransparencyPercent":31}
            """)!;
        var model = Model(settings); model.Open(); model.OpenSettings();
        ShortcutConfiguration? saved = null; var native = new List<ShortcutConfiguration>(); var disposed = false;
        model.OpenShortcutUpdateScope = () => new Scope(() => disposed = true);
        model.ApplyShortcutBindings = config => { native.Add(config); return new(true); };
        model.SaveShortcutSettings = config => { saved = config; return Task.CompletedTask; };
        Assert.True(model.SetShortcutDraft("launcher", new(HotkeyModifiers.Control | HotkeyModifiers.Alt, 0x70)));
        Assert.True(model.SetShortcutDraft("Activate", new(HotkeyModifiers.Control, 0x0D)));
        Assert.True(await model.ApplyShortcutDraftsAsync()); Assert.True(disposed); Assert.Single(native); Assert.NotNull(saved);
        Assert.Equal(31, model.Settings.TransparencyPercent); Assert.Equal("keep", model.Settings.AdditionalData!["FutureSettings"].GetProperty("nested").GetString());
        Assert.Equal(42, model.Settings.Hotkey.AdditionalData!["FutureGesture"].GetProperty("value").GetInt32());
        Assert.Equal("keep", model.Settings.SceneShortcuts.Activate.AdditionalData!["FutureLocal"].GetString());
        Assert.True(model.Settings.SceneShortcuts.AdditionalData!["FutureScene"].GetBoolean());
        Assert.Equal("Ctrl + Alt + F1", model.HotkeyLabel); Assert.False(model.IsSavingLayout);
    }

    [Fact]
    public async Task ViewModelFailureKeepsOldSettingsAndPendingSaveRejectsDuplicateChanges()
    {
        var model = Model(new()); model.Open(); model.OpenSettings();
        var original = model.Settings; var saving = new TaskCompletionSource(); var bindings = ShortcutConfiguration.From(original);
        model.ApplyShortcutBindings = config => { bindings = config; return new(true); };
        model.SaveShortcutSettings = _ => saving.Task;
        model.SetShortcutDraft("launcher", Changed().Launcher); var operation = model.ApplyShortcutDraftsAsync();
        Assert.False(model.CanApplyShortcuts); Assert.True(model.IsSavingLayout);
        Assert.False(model.SetShortcutDraft("launcher", HotkeyGesture.Default)); Assert.False(await model.ApplyShortcutDraftsAsync());
        saving.SetException(new IOException("fixture disk")); Assert.False(await operation);
        Assert.Same(original, model.Settings); Assert.Equal(ShortcutConfiguration.From(original), bindings);
        Assert.False(model.IsSavingLayout); Assert.True(model.CanApplyShortcuts); Assert.Contains("原绑定已恢复", model.ShortcutStatus);
    }

    [Fact]
    public async Task ShortcutBindingsReloadInSchemaOneWithoutDroppingUnknownFields()
    {
        var folder = Path.Combine(Environment.CurrentDirectory, "work", "shortcut-check-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            var settings = JsonSerializer.Deserialize<LauncherSettings>("""
                {"FutureSettings":123,"Hotkey":{"Modifiers":3,"VirtualKey":32,"FutureHotkey":"keep"},
                 "ScreenLockHotkey":{"Modifiers":3,"VirtualKey":113,"FutureLock":true},
                 "SceneShortcuts":{"Activate":{"Modifiers":2,"VirtualKey":13},"FutureNavigation":{"x":1}}}
                """)!;
            var store = new SqliteLauncherStore(Path.Combine(folder, "launcher.db")); await store.InitializeAsync();
            await store.SaveSettingsAsync(settings); var restored = (await new SqliteLauncherStore(Path.Combine(folder, "launcher.db")).LoadSettingsAsync())!;
            Assert.Equal(JsonSerializer.Serialize(ShortcutConfiguration.From(settings)), JsonSerializer.Serialize(ShortcutConfiguration.From(restored)));
            Assert.Equal("keep", restored.Hotkey.AdditionalData!["FutureHotkey"].GetString());
            Assert.True(restored.ScreenLockHotkey.AdditionalData!["FutureLock"].GetBoolean());
            Assert.Equal(1, restored.SceneShortcuts.AdditionalData!["FutureNavigation"].GetProperty("x").GetInt32());
            Assert.Equal(123, restored.AdditionalData!["FutureSettings"].GetInt32());
        }
        finally { Directory.Delete(folder, true); }
    }

    private static ShortcutConfiguration Changed() => ShortcutConfiguration.Defaults with { Launcher = new(HotkeyModifiers.Control | HotkeyModifiers.Alt, 0x70) };
    private static MainViewModel Model(LauncherSettings settings) => new(CatalogSnapshot.Empty, settings, new HoneycombLayoutEngine(), new NoLaunch(), false);
    private sealed class NoLaunch : IApplicationLauncher { public void Launch(LauncherItem item) => throw new InvalidOperationException("Never launch."); }
    private sealed class Scope(Action dispose) : IDisposable { public void Dispose() => dispose(); }
    private sealed class ConfigurableInput : IScreenInputGuard
    {
        public HotkeyGesture? Gesture, Reject;
        public int Engagements;
        public event Action? UnlockRequested { add { } remove { } }
        public event Action? ActivityDetected { add { } remove { } }
        public event Action<string>? Faulted { add { } remove { } }
        public void ConfigureUnlockGesture(HotkeyGesture gesture)
        { if (ShortcutConfiguration.Same(gesture, Reject ?? new(0, 0))) throw new IOException("fixture guard failure"); Gesture = gesture; }
        public void Engage() => Engagements++;
        public void Release() { }
        public void Dispose() { }
    }
    private sealed class ConfigurablePresentation : IScreenLockPresentation
    {
        public HotkeyGesture? Gesture, Reject;
        public event Action<string>? Faulted { add { } remove { } }
        public void ConfigureUnlockGesture(HotkeyGesture gesture)
        { if (ShortcutConfiguration.Same(gesture, Reject ?? new(0, 0))) throw new IOException("fixture presentation failure"); Gesture = gesture; }
        public void Show() { }
        public void Hide() { }
        public void NotifyActivity() { }
        public void Dispose() { }
    }
}

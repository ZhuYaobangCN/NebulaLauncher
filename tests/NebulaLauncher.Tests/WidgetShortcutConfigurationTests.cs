using System.Text.Json;
using Microsoft.Data.Sqlite;
using NebulaLauncher.Core.Models;
using NebulaLauncher.Infrastructure.Windows.Persistence;

namespace NebulaLauncher.Tests;

public sealed class WidgetShortcutConfigurationTests
{
    private static readonly HotkeyGesture TimerKey = new(HotkeyModifiers.Control | HotkeyModifiers.Alt, 0x77);
    private static readonly HotkeyGesture DateKey = new(HotkeyModifiers.Control | HotkeyModifiers.Alt, 0x78);
    private static readonly HotkeyGesture SystemStatusKey = new(HotkeyModifiers.Control | HotkeyModifiers.Alt, 0x79);

    [Fact]
    public void ExistingSettingsRetainTheirActivationDefaultsAndWidgetsStartWithoutKeys()
    {
        var settings = JsonSerializer.Deserialize<LauncherSettings>("{}")!;
        Assert.True(settings.ScreenFlipHotkeyEnabled);
        Assert.True(settings.ScreenLockHotkeyEnabled);
        Assert.Null(settings.TimerWidgetHotkey);
        Assert.Null(settings.DateWidgetHotkey);
        Assert.Null(settings.SystemStatusWidgetHotkey);
        var configuration = ShortcutConfiguration.From(settings);
        configuration.Validate();
        Assert.Equal(ShortcutConfiguration.Defaults, configuration);
    }

    [Fact]
    public void OptionalWidgetKeysCanBeAssignedAndClearedWithoutRemovingUnlockOrFeatureChoices()
    {
        var original = new LauncherSettings { ScreenFlipEnabled = false, ScreenLockEnabled = true };
        var configured = ShortcutConfiguration.From(original) with { TimerWidget = TimerKey, DateWidget = DateKey, SystemStatusWidget = SystemStatusKey };
        configured.Validate();
        var assigned = configured.Patch(original);
        Assert.Equal(TimerKey, assigned.TimerWidgetHotkey);
        Assert.Equal(DateKey, assigned.DateWidgetHotkey);
        Assert.Equal(SystemStatusKey, assigned.SystemStatusWidgetHotkey);
        var cleared = configured with
        {
            TimerWidget = null, DateWidget = null, SystemStatusWidget = null,
            ScreenFlipHotkeyEnabled = false, ScreenLockHotkeyEnabled = false
        };
        cleared.Validate();
        var saved = cleared.Patch(assigned);
        Assert.Null(saved.TimerWidgetHotkey);
        Assert.Null(saved.DateWidgetHotkey);
        Assert.Null(saved.SystemStatusWidgetHotkey);
        Assert.False(saved.ScreenFlipHotkeyEnabled);
        Assert.False(saved.ScreenLockHotkeyEnabled);
        Assert.False(saved.ScreenFlipEnabled);
        Assert.True(saved.ScreenLockEnabled);
        Assert.Equal(original.ScreenFlipHotkey, saved.ScreenFlipHotkey);
        Assert.Equal(original.ScreenLockHotkey, saved.ScreenLockHotkey);
    }

    [Fact]
    public void DisabledFlipActivationDoesNotReserveItsRetainedKey()
    {
        var disabled = ShortcutConfiguration.Defaults with
        {
            ScreenFlipHotkeyEnabled = false,
            TimerWidget = HotkeyGesture.ScreenFlip
        };
        disabled.Validate();
        Assert.Throws<ArgumentException>(() => (disabled with { ScreenFlipHotkeyEnabled = true }).Validate());
    }

    [Fact]
    public void ClearingLockActivationAlwaysRetainsAnExclusiveValidUnlockCombination()
    {
        var disabled = ShortcutConfiguration.Defaults with { ScreenLockHotkeyEnabled = false };
        disabled.Validate();
        Assert.Throws<ArgumentException>(() => (disabled with { TimerWidget = disabled.ScreenLock }).Validate());
        Assert.Throws<ArgumentException>(() => (disabled with { DateWidget = disabled.ScreenLock }).Validate());
        Assert.Throws<ArgumentException>(() => (disabled with { SystemStatusWidget = disabled.ScreenLock }).Validate());
        Assert.Throws<ArgumentException>(() => (disabled with { Launcher = disabled.ScreenLock }).Validate());
        Assert.ThrowsAny<ArgumentException>(() => (disabled with { ScreenLock = null! }).Validate());
        Assert.Throws<ArgumentException>(() => (disabled with { ScreenLock = new(0, 0x4C) }).Validate());
    }

    [Theory]
    [InlineData(HotkeyModifiers.Control | HotkeyModifiers.Alt, 0x20u)]
    [InlineData(HotkeyModifiers.Control | HotkeyModifiers.Alt, 0x26u)]
    [InlineData(HotkeyModifiers.Control | HotkeyModifiers.Shift, 0x4Cu)]
    public void WidgetKeysCannotDuplicateExistingGlobalOrUnlockKeys(HotkeyModifiers modifiers, uint key)
    {
        var gesture = new HotkeyGesture(modifiers, key);
        Assert.Throws<ArgumentException>(() => (ShortcutConfiguration.Defaults with { TimerWidget = gesture }).Validate());
        Assert.Throws<ArgumentException>(() => (ShortcutConfiguration.Defaults with { DateWidget = gesture }).Validate());
        Assert.Throws<ArgumentException>(() => (ShortcutConfiguration.Defaults with { SystemStatusWidget = gesture }).Validate());
    }

    [Fact]
    public void WidgetKeysCannotDuplicateEachOtherOrSceneBindings()
    {
        Assert.Throws<ArgumentException>(() => (ShortcutConfiguration.Defaults with { TimerWidget = TimerKey, DateWidget = TimerKey }).Validate());
        Assert.Throws<ArgumentException>(() => (ShortcutConfiguration.Defaults with { TimerWidget = TimerKey, SystemStatusWidget = TimerKey }).Validate());
        Assert.Throws<ArgumentException>(() => (ShortcutConfiguration.Defaults with { DateWidget = DateKey, SystemStatusWidget = DateKey }).Validate());
        var configuration = ShortcutConfiguration.Defaults with { TimerWidget = TimerKey, DateWidget = DateKey };
        Assert.Throws<ArgumentException>(() => (configuration with { Scene = configuration.Scene with { Activate = TimerKey } }).Validate());
        Assert.Throws<ArgumentException>(() => (configuration with { Scene = configuration.Scene with { Back = DateKey } }).Validate());
        Assert.Throws<ArgumentException>(() => (configuration with { SystemStatusWidget = SystemStatusKey,
            Scene = configuration.Scene with { Back = SystemStatusKey } }).Validate());
    }

    [Theory]
    [InlineData((HotkeyModifiers)0, 0x41u)]
    [InlineData(HotkeyModifiers.Shift, 0x41u)]
    [InlineData(HotkeyModifiers.Shift, 0xBAu)]
    [InlineData(HotkeyModifiers.Windows, 0x4Cu)]
    [InlineData(HotkeyModifiers.Control | HotkeyModifiers.Alt, 0x2Eu)]
    [InlineData(HotkeyModifiers.Control | HotkeyModifiers.Shift, 0x1Bu)]
    [InlineData((HotkeyModifiers)16, 0x70u)]
    public void OptionalWidgetKeysUseTheExistingGlobalKeyRestrictions(HotkeyModifiers modifiers, uint key)
    {
        var gesture = new HotkeyGesture(modifiers, key);
        Assert.Throws<ArgumentException>(() => (ShortcutConfiguration.Defaults with { TimerWidget = gesture }).Validate());
        Assert.Throws<ArgumentException>(() => (ShortcutConfiguration.Defaults with { DateWidget = gesture }).Validate());
        Assert.Throws<ArgumentException>(() => (ShortcutConfiguration.Defaults with { SystemStatusWidget = gesture }).Validate());
    }

    [Fact]
    public void NullableWidgetKeysDoNotWeakenSearchOrRecentDigitSceneGuards()
    {
        var configuration = ShortcutConfiguration.Defaults with { TimerWidget = null, DateWidget = null, ScreenFlipHotkeyEnabled = false, ScreenLockHotkeyEnabled = false };
        Assert.Throws<ArgumentException>(() => (configuration with { Scene = configuration.Scene with { Activate = new(0, 0x41) } }).Validate());
        Assert.Throws<ArgumentException>(() => (configuration with { Scene = configuration.Scene with { Activate = new(0, 0xBA) } }).Validate());
        Assert.Throws<ArgumentException>(() => (configuration with { Scene = configuration.Scene with { Activate = new(0, 0x31) } }).Validate());
        var legacy = configuration with { Scene = configuration.Scene with { Activate = new(0, 0x31) } };
        (legacy with { TimerWidget = TimerKey }).ValidateForUpdate(legacy);
        Assert.Throws<ArgumentException>(() => (legacy with { Scene = legacy.Scene with { Activate = new(0, 0x32) } }).ValidateForUpdate(legacy));
    }

    [Fact]
    public async Task SettingsRoundTripRetainsOptionalKeysProfilesAndUnknownDataWithoutSchemaChange()
    {
        var initial = JsonSerializer.Deserialize<LauncherSettings>("""
            {"TransparencyPercent":31,"ScreenFlipEnabled":false,"ScreenLockEnabled":true,
             "ScreenFlipHotkeyEnabled":false,"ScreenLockHotkeyEnabled":false,
             "ScreenLockHotkey":{"Modifiers":6,"VirtualKey":76,"FutureUnlock":{"keep":true}},
             "TimerWidgetHotkey":{"Modifiers":3,"VirtualKey":119,"FutureTimer":[1,2]},
             "DateWidgetHotkey":null,"SystemStatusWidgetHotkey":{"Modifiers":3,"VirtualKey":121,"FutureStatus":{"keep":true}},
             "Widgets":[{"Id":"timer","Title":"保留计时","Scale":1.7,"FutureWidget":5}],
             "FutureSettings":{"nested":{"keep":true}}}
            """)!;
        var configuration = ShortcutConfiguration.From(initial) with { DateWidget = DateKey };
        configuration.Validate();
        var patched = configuration.Patch(initial);
        Assert.Same(initial.Widgets, patched.Widgets);
        Assert.Same(initial.AdditionalData, patched.AdditionalData);
        var root = Path.GetFullPath(Path.Combine(Environment.GetEnvironmentVariable("NEBULA_TEST_ROOT") ?? "work/test-data", "widget-hotkeys-" + Guid.NewGuid().ToString("N")));
        Directory.CreateDirectory(root);
        var database = Path.Combine(root, "fixture.db");
        var store = new SqliteLauncherStore(database);
        await store.InitializeAsync();
        await store.SaveSettingsAsync(patched);
        var restored = (await store.LoadSettingsAsync())!;
        Assert.False(restored.ScreenFlipHotkeyEnabled);
        Assert.False(restored.ScreenLockHotkeyEnabled);
        Assert.Equal(DateKey, restored.DateWidgetHotkey);
        Assert.True(restored.SystemStatusWidgetHotkey!.AdditionalData!["FutureStatus"].GetProperty("keep").GetBoolean());
        Assert.True(restored.ScreenLockHotkey.AdditionalData!["FutureUnlock"].GetProperty("keep").GetBoolean());
        Assert.Equal(2, restored.TimerWidgetHotkey!.AdditionalData!["FutureTimer"].GetArrayLength());
        Assert.Equal(1.7, Assert.Single(restored.Widgets).Scale);
        Assert.Equal(5, restored.Widgets[0].AdditionalData!["FutureWidget"].GetInt32());
        Assert.True(restored.AdditionalData!["FutureSettings"].GetProperty("nested").GetProperty("keep").GetBoolean());
        Assert.Equal(31, restored.TransparencyPercent);
        Assert.False(restored.ScreenFlipEnabled);
        Assert.True(restored.ScreenLockEnabled);
        var cleared = (ShortcutConfiguration.From(restored) with { TimerWidget = null, DateWidget = null, SystemStatusWidget = null }).Patch(restored);
        await store.SaveSettingsAsync(cleared);
        Assert.Null((await store.LoadSettingsAsync())!.TimerWidgetHotkey);
        Assert.Null((await store.LoadSettingsAsync())!.SystemStatusWidgetHotkey);
        using var connection = new SqliteConnection("Data Source=" + database);
        connection.Open();
        using var command = connection.CreateCommand(); command.CommandText = "PRAGMA user_version";
        Assert.Equal(1L, command.ExecuteScalar());
    }
}

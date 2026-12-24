using System.Text.Json;
using NebulaLauncher.App.ViewModels;
using NebulaLauncher.Application.Contracts;
using NebulaLauncher.Application.Settings;
using NebulaLauncher.Core.Layout;
using NebulaLauncher.Core.Models;
using NebulaLauncher.Infrastructure.Windows.Persistence;

namespace NebulaLauncher.Tests;

public sealed class AuxiliaryFeatureSettingsTests
{
    [Fact]
    public async Task IndependentSwitchesReloadInSchemaOneAndKeepUnknownSettings()
    {
        var settings = JsonSerializer.Deserialize<LauncherSettings>("""
            {"FutureSettings":{"nested":42},"RecentApplicationIds":["app"],"TransparencyPercent":37,
             "ProxyConnection":{"FutureConnection":"keep"},"ScreenLockHotkey":{"Modifiers":6,"VirtualKey":76,"FutureGesture":7}}
            """)!;
        Assert.True(settings.ScreenFlipEnabled); Assert.True(settings.ScreenLockEnabled);
        var root = Environment.GetEnvironmentVariable("NEBULA_TEST_ROOT") ?? Path.Combine(AppContext.BaseDirectory, "test-data");
        var store = new SqliteLauncherStore(Path.Combine(root, "auxiliary-switches", Guid.NewGuid().ToString("N"), "launcher.db"));
        await store.InitializeAsync();
        await store.SaveSettingsAsync(settings with { ScreenFlipEnabled = false });
        var restored = (await store.LoadSettingsAsync())!;
        Assert.False(restored.ScreenFlipEnabled); Assert.True(restored.ScreenLockEnabled);
        Assert.Equal(37, restored.TransparencyPercent); Assert.Equal("app", Assert.Single(restored.RecentApplicationIds));
        Assert.Equal(42, restored.AdditionalData!["FutureSettings"].GetProperty("nested").GetInt32());
        Assert.Equal("keep", restored.ProxyConnection.AdditionalData!["FutureConnection"].GetString());
        Assert.Equal(7, restored.ScreenLockHotkey.AdditionalData!["FutureGesture"].GetInt32());
        await store.SaveSettingsAsync(restored with { ScreenLockEnabled = false });
        Assert.False((await store.LoadSettingsAsync())!.ScreenLockEnabled);
    }

    [Fact]
    public async Task FailedRegistrationDoesNotPersistOrChangeTheOtherSwitch()
    {
        var model = Model(); model.Open(); model.OpenSettings();
        var saves = 0;
        model.ApplyAuxiliaryFeature = (_, _) => new(false, true, "无法更改。");
        model.SaveAuxiliaryFeature = (_, _) => { saves++; return Task.CompletedTask; };
        Assert.False(await model.SetAuxiliaryFeatureEnabledAsync(AuxiliaryFeature.ScreenFlip, false));
        Assert.True(model.ScreenFlipEnabled); Assert.True(model.ScreenLockEnabled); Assert.Equal(0, saves);
        Assert.Contains("无法更改", model.AuxiliaryFeatureStatus);
    }

    [Fact]
    public async Task SaveFailureRestoresRuntimeAndLeavesCommittedSettings()
    {
        var model = Model(); model.Open(); model.OpenSettings(); var runtime = true; var calls = new List<bool>();
        model.ApplyAuxiliaryFeature = (_, enabled) => { runtime = enabled; calls.Add(enabled); return new(true, runtime); };
        model.SaveAuxiliaryFeature = (_, _) => throw new IOException("fixture");
        Assert.False(await model.SetAuxiliaryFeatureEnabledAsync(AuxiliaryFeature.ScreenLock, false));
        Assert.True(runtime); Assert.True(model.ScreenLockEnabled); Assert.True(model.Settings.ScreenLockEnabled);
        Assert.Equal(new[] { false, true }, calls); Assert.Contains("恢复原开关", model.AuxiliaryFeatureStatus);
        Assert.False(model.IsSavingLayout); Assert.True(model.CanChangeAuxiliaryFeatures);
    }

    [Fact]
    public async Task RollbackConflictReportsActualStateInsteadOfClaimingRestoration()
    {
        var model = Model(); model.Open(); model.OpenSettings(); var calls = 0;
        model.ApplyAuxiliaryFeature = (_, _) => ++calls == 1 ? new(true, false) : new(false, false, "快捷键被占用。");
        model.SaveAuxiliaryFeature = (_, _) => throw new IOException("fixture");
        Assert.False(await model.SetAuxiliaryFeatureEnabledAsync(AuxiliaryFeature.ScreenLock, false));
        Assert.False(model.ScreenLockEnabled); Assert.True(model.Settings.ScreenLockEnabled);
        Assert.Contains("未能恢复", model.AuxiliaryFeatureStatus);
        model.ApplyAuxiliaryFeature = (_, enabled) => new(true, enabled); model.SaveAuxiliaryFeature = (_, _) => Task.CompletedTask;
        Assert.True(await model.SetAuxiliaryFeatureEnabledAsync(AuxiliaryFeature.ScreenLock, true));
        Assert.True(model.ScreenLockEnabled);
    }

    [Fact]
    public async Task SavingSuspendsOtherChangesRetainsSceneAndHoldsUpdateScopeUntilDone()
    {
        var model = Model(); model.Open(); model.SearchInitial('A'); var tiles = model.Tiles; model.OpenSettings();
        var pending = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var scope = new Scope(); model.OpenShortcutUpdateScope = () => scope;
        model.ApplyAuxiliaryFeature = (_, enabled) => { Assert.False(scope.Disposed); return new(true, enabled); };
        model.SaveAuxiliaryFeature = (_, _) => pending.Task;
        var save = model.SetAuxiliaryFeatureEnabledAsync(AuxiliaryFeature.ScreenFlip, false);
        Assert.True(model.IsSavingAuxiliaryFeatures); Assert.False(model.CanChangeAuxiliaryFeatures); Assert.False(scope.Disposed);
        Assert.False(await model.SetAuxiliaryFeatureEnabledAsync(AuxiliaryFeature.ScreenLock, false));
        var flush = model.FlushAppearanceAsync(); Assert.False(flush.IsCompleted);
        model.CloseSettings(); Assert.False(model.OpenSettings()); pending.SetResult(); Assert.True(await save); await flush;
        Assert.True(model.OpenSettings());
        Assert.True(scope.Disposed); Assert.True(model.IsSettingsOpen); Assert.Same(tiles, model.Tiles);
        Assert.False(model.ScreenFlipEnabled); Assert.True(model.ScreenLockEnabled);
        Assert.Equal(37, model.Settings.TransparencyPercent); Assert.Equal(42, model.Settings.AdditionalData!["future"].GetInt32());
    }

    [Fact]
    public async Task HiddenRecordingAndInvalidFeaturesCannotChangeState()
    {
        var model = Model(); Assert.False(await model.SetAuxiliaryFeatureEnabledAsync(AuxiliaryFeature.ScreenFlip, false));
        model.Open(); model.OpenSettings(); model.IsRecordingShortcut = true;
        Assert.False(await model.SetAuxiliaryFeatureEnabledAsync(AuxiliaryFeature.ScreenLock, false));
        model.IsRecordingShortcut = false; Assert.False(await model.SetAuxiliaryFeatureEnabledAsync((AuxiliaryFeature)99, false));
        Assert.True(await model.SetAuxiliaryFeatureEnabledAsync(AuxiliaryFeature.ScreenFlip, false));
        Assert.False(model.ScreenFlipEnabled); Assert.True(model.ScreenLockEnabled);
        Assert.Contains("仅在本次预览", model.AuxiliaryFeatureStatus);
    }

    private static MainViewModel Model() => new(new([new("group", "分类", "#33AAAA")],
        [new("app", "App", "group", "fixture", new(LaunchTargetKind.Executable, @"C:\NeverRun.exe"))]),
        new() { TransparencyPercent = 37, AdditionalData = new() { ["future"] = JsonSerializer.SerializeToElement(42) } },
        new HoneycombLayoutEngine(), new NeverLaunch(), true);
    private sealed class NeverLaunch : IApplicationLauncher { public void Launch(LauncherItem item) => throw new InvalidOperationException("No real activation."); }
    private sealed class Scope : IDisposable { public bool Disposed; public void Dispose() => Disposed = true; }
}

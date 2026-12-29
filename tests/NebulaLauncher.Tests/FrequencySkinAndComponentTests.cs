using System.Text.Json;
using NebulaLauncher.App.Features;
using NebulaLauncher.App.ViewModels;
using NebulaLauncher.Application.Catalog;
using NebulaLauncher.Application.Contracts;
using NebulaLauncher.Application.Settings;
using NebulaLauncher.Core.Appearance;
using NebulaLauncher.Core.Interaction;
using NebulaLauncher.Core.Layout;
using NebulaLauncher.Core.Models;
using NebulaLauncher.Infrastructure.Windows.Discovery;
using Xunit;

namespace NebulaLauncher.Tests;

public sealed class FrequencySkinAndComponentTests
{
    private static readonly DateTimeOffset BaseUtc = new(2026, 12, 29, 10, 0, 0, TimeSpan.Zero);

    private static CatalogSnapshot SampleCatalog(int count = 6) => new(
        [new("dev", "开发工具", "#63D9DC")],
        Enumerable.Range(0, count).Select(i => new LauncherItem(
            $"app:{i}", $"App {(char)('A' + i)}", "dev", "fixture",
            new(LaunchTargetKind.Executable, $@"C:\Fixture\App{i}.exe"), true)).ToArray());

    [Fact]
    public void UsagePolicyOrdersHigherFrequencyFirstWithRecencyAndRecentTieBreakers()
    {
        var items = SampleCatalog(5).Items;
        var usage = new Dictionary<string, ApplicationUsageRecord>(StringComparer.Ordinal)
        {
            ["app:3"] = new(5, BaseUtc.AddMinutes(-30)),
            ["app:1"] = new(5, BaseUtc.AddMinutes(-5)),
            ["app:4"] = new(2, BaseUtc.AddMinutes(-1))
        };

        var ordered = ApplicationUsagePolicy.OrderByFrequency(items, usage, recentIds: ["app:2"]);

        Assert.Equal(["app:1", "app:3", "app:4", "app:2", "app:0"], ordered.Select(x => x.Id).ToArray());
    }

    [Fact]
    public void UsagePolicyRecordIncrementsCountAndPreservesNewerTimestamp()
    {
        IReadOnlyDictionary<string, ApplicationUsageRecord> usage = new Dictionary<string, ApplicationUsageRecord>(StringComparer.Ordinal);
        usage = ApplicationUsagePolicy.RecordSuccessfulActivation(usage, "app:2", BaseUtc);
        usage = ApplicationUsagePolicy.RecordSuccessfulActivation(usage, "app:2", BaseUtc.AddMinutes(5));
        usage = ApplicationUsagePolicy.RecordSuccessfulActivation(usage, "app:2", BaseUtc.AddMinutes(2));

        Assert.Equal(3, usage["app:2"].LaunchCount);
        Assert.Equal(BaseUtc.AddMinutes(5), usage["app:2"].LastUsedUtc);
    }

    [Fact]
    public async Task FrequencyOrderingPlacesHighUsageInInnerRingsWhileRespectingManualPositions()
    {
        var catalog = SampleCatalog(12);
        var settings = new LauncherSettings
        {
            ApplicationUsage = new Dictionary<string, ApplicationUsageRecord>(StringComparer.Ordinal)
            {
                ["app:11"] = new(20, BaseUtc.AddMinutes(10)),
                ["app:7"] = new(8, BaseUtc.AddMinutes(5))
            }
        };
        // Pin app:0 at a distant outer cell (3, 0); high-frequency app:11 and app:7 must stay in inner ring.
        var manualKey = LayoutCustomizations.ApplicationKey("dev", "app:0");
        var pinned = new UserCustomization(manualKey, Position: new(3, 0));
        var saved = new List<UserCustomization>();
        var model = new MainViewModel(catalog, settings, new HoneycombLayoutEngine(), new StubLauncher(), isDemo: true,
            customizations: [pinned])
        {
            SaveLayoutAsync = changes => { saved.AddRange(changes); return Task.CompletedTask; }
        };

        model.Open();
        model.Expand("dev");

        var anchor = model.ExpansionAnchor!.Value;
        var byId = model.Tiles.Where(t => !t.IsCategory).ToDictionary(t => t.Id);
        var highFreqDist = byId["app:11"].Placement.Center.DistanceTo(anchor);
        var lowFreqDist = byId["app:9"].Placement.Center.DistanceTo(anchor);
        var pinnedCell = EditableLayout.ToCell(byId["app:0"].Placement.Center, anchor, model.Settings.Layout);
        Assert.Equal(new(3, 0), pinnedCell);
        Assert.True(highFreqDist < lowFreqDist, "High-frequency app should sit closer to the category center than low-frequency app.");

        // Resetting category layout removes manual pin and restores pure frequency-based arrangement.
        model.ToggleEditing();
        Assert.True(model.CanResetLayout);
        Assert.Equal("恢复本分类高频自动排布", model.ResetLayoutLabel);
        Assert.True(await model.ResetLayoutAsync());
        var afterReset = model.Tiles.Where(t => !t.IsCategory).ToDictionary(t => t.Id);
        Assert.True(afterReset["app:0"].Placement.Center.DistanceTo(anchor) < byId["app:0"].Placement.Center.DistanceTo(anchor),
            "Resetting category layout should release the manually pinned outer cell.");
        Assert.True(afterReset["app:11"].Placement.Center.DistanceTo(anchor) < afterReset["app:9"].Placement.Center.DistanceTo(anchor),
            "High-frequency app should remain in the inner honeycomb ring after reset.");
    }

    [Fact]
    public void SearchOrdersHighFrequencyMatchesBeforeLowFrequencyMatches()
    {
        var catalog = new CatalogSnapshot(
            [new("dev", "开发工具", "#63D9DC")],
            [
                new("app:alpha", "Alpha Tool", "dev", "fixture", new(LaunchTargetKind.Executable, @"C:\Fixture\a.exe"), true),
                new("app:atlas", "Atlas Studio", "dev", "fixture", new(LaunchTargetKind.Executable, @"C:\Fixture\b.exe"), true),
                new("app:apex", "Apex Client", "dev", "fixture", new(LaunchTargetKind.Executable, @"C:\Fixture\c.exe"), true)
            ]);
        var settings = new LauncherSettings
        {
            ApplicationUsage = new Dictionary<string, ApplicationUsageRecord>(StringComparer.Ordinal)
            {
                ["app:atlas"] = new(12, BaseUtc),
                ["app:apex"] = new(4, BaseUtc)
            }
        };
        var model = new MainViewModel(catalog, settings, new HoneycombLayoutEngine(), new StubLauncher(), isDemo: true);
        model.Open();
        Assert.True(model.SearchInitial('A'));

        Assert.Equal(["app:atlas", "app:apex", "app:alpha"], model.Tiles.Select(t => t.Id).ToArray());
    }

    [Fact]
    public async Task PresetSkinsValidatePersistAndRollbackOnSaveFailure()
    {
        Assert.True(LauncherSkins.All.Count >= 5);
        Assert.Equal(LauncherSkins.All.Count, LauncherSkins.All.Select(s => s.Id).Distinct(StringComparer.Ordinal).Count());
        Assert.Equal(LauncherSkins.DefaultId, LauncherSkins.Resolve("unknown-skin-v99").Id);
        Assert.True(LauncherSkins.Resolve(LauncherSkins.FrostLightId).Palette.IsLight);
        Assert.False(LauncherSkins.Resolve(LauncherSkins.NebulaDeepId).Palette.IsLight);

        string? savedSkin = null;
        var failNext = false;
        var model = new MainViewModel(SampleCatalog(2), new(), new HoneycombLayoutEngine(), new StubLauncher(), isDemo: false)
        {
            SaveSkinAsync = id => failNext ? Task.FromException(new IOException("disk full")) : Task.Run(() => savedSkin = id)
        };
        model.Open();
        Assert.True(model.OpenSettings());
        Assert.Equal(LauncherSkins.NebulaDeepId, model.ActiveSkinId);
        Assert.False(model.CanRestoreDefaultSkin);

        Assert.True(await model.SelectSkinAsync(LauncherSkins.ObsidianGoldId));
        Assert.Equal(LauncherSkins.ObsidianGoldId, model.ActiveSkinId);
        Assert.Equal(LauncherSkins.ObsidianGoldId, savedSkin);
        Assert.True(model.CanRestoreDefaultSkin);

        failNext = true;
        Assert.False(await model.SelectSkinAsync(LauncherSkins.FrostLightId));
        Assert.Equal(LauncherSkins.ObsidianGoldId, model.ActiveSkinId);

        failNext = false;
        Assert.True(await model.RestoreDefaultSkinAsync());
        Assert.Equal(LauncherSkins.NebulaDeepId, model.ActiveSkinId);
    }

    [Fact]
    public async Task LightweightComponentDefaultsUpgradeCompatibilityAndLazyModulesWork()
    {
        // Brand-new WindowsDefaults starts ultra-lightweight with optional modules off.
        var fresh = WindowsDefaults.CreateSettings();
        Assert.False(fresh.ScreenFlipEnabled);
        Assert.False(fresh.ScreenLockEnabled);
        Assert.False(fresh.Components.NetworkRulesEnabled);
        Assert.False(fresh.Components.InputMethodRulesEnabled);

        // Upgrading beta.5 settings JSON (missing Components/SkinId/ApplicationUsage) preserves existing behavior.
        var legacyJson = """{"TransparencyPercent":25,"ScreenFlipEnabled":true,"ScreenLockEnabled":true}""";
        var upgraded = JsonSerializer.Deserialize<LauncherSettings>(legacyJson)!;
        Assert.True(upgraded.Components.NetworkRulesEnabled);
        Assert.True(upgraded.Components.InputMethodRulesEnabled);
        Assert.Equal(LauncherSkins.DefaultId, upgraded.SkinId);
        Assert.Empty(upgraded.ApplicationUsage);

        // LazyNetworkEnvironment does not construct inner adapter while disabled, and disposes immediately on disable.
        var created = 0;
        var disposed = 0;
        using var lazyNet = new LazyNetworkEnvironment(() =>
        {
            created++;
            return new TrackingNetworkEnvironment(() => disposed++);
        }, initialEnabled: false);
        Assert.False(lazyNet.IsMaterialized);
        var disabledState = await lazyNet.ReadAsync(new(), CancellationToken.None);
        Assert.NotNull(disabledState.Error);
        Assert.Equal(0, created);

        lazyNet.SetEnabled(true);
        Assert.False(lazyNet.IsMaterialized);
        var activeState = await lazyNet.ReadAsync(new(), CancellationToken.None);
        Assert.Null(activeState.Error);
        Assert.Equal(1, created);
        Assert.True(lazyNet.IsMaterialized);

        lazyNet.SetEnabled(false);
        Assert.False(lazyNet.IsMaterialized);
        Assert.Equal(1, disposed);

        // LazyWidgetScriptEngine stays unmaterialized until a desktop widget script executes.
        var lazyScripts = new LazyWidgetScriptEngine();
        Assert.False(lazyScripts.IsMaterialized);
    }

    [Fact]
    public async Task DisablingNetworkComponentSkipsPreLaunchCheckAndRollsBackOnSaveError()
    {
        var catalog = SampleCatalog(1);
        var launcher = new StubLauncher();
        var rule = new UserCustomization("app:0", NetworkRule: new(NetworkConditionKind.ProxyOff));
        var networkEnabled = false;
        var failSave = false;
        var model = new MainViewModel(catalog, new() { Components = LauncherComponentSettings.LightweightDefaults },
            new HoneycombLayoutEngine(), launcher, isDemo: false, customizations: [rule],
            networkEnvironment: new UnavailableNetworkEnvironment())
        {
            SaveActivationHistory = (_, _) => Task.CompletedTask,
            ApplyOptionalComponent = (component, enabled) =>
            {
                if (component == OptionalLauncherComponent.NetworkRules) networkEnabled = enabled;
                return new(true, enabled);
            },
            SaveOptionalComponent = (_, _) => failSave ? Task.FromException(new IOException("write error")) : Task.CompletedTask
        };

        model.Open();
        model.Expand("dev");
        await model.ActivateAsync(model.Tiles.Single(t => !t.IsCategory));
        // Network rules component is disabled -> app launches directly without blocking prompt, and records usage!
        Assert.False(model.IsLaunchPromptOpen);
        Assert.Equal(["app:0"], launcher.Opened);
        Assert.Equal(1, model.Settings.ApplicationUsage["app:0"].LaunchCount);

        // Enabling succeeds and updates runtime flag.
        model.Open();
        Assert.True(model.OpenWidgetLibrary());
        Assert.True(await model.SetOptionalComponentEnabledAsync(OptionalLauncherComponent.NetworkRules, true));
        Assert.True(model.NetworkRulesEnabled);
        Assert.True(networkEnabled);

        // Save failure rolls back runtime state cleanly.
        failSave = true;
        Assert.False(await model.SetOptionalComponentEnabledAsync(OptionalLauncherComponent.NetworkRules, false));
        Assert.True(model.NetworkRulesEnabled);
        Assert.True(networkEnabled);
    }

    private sealed class StubLauncher : IApplicationLauncher
    {
        public List<string> Opened { get; } = [];
        public void Launch(LauncherItem item) => Opened.Add(item.Id);
    }

    private sealed class TrackingNetworkEnvironment(Action onDispose) : INetworkEnvironment, IDisposable
    {
        public Task<NetworkEnvironmentState> ReadAsync(MihomoConnectionSettings connection, CancellationToken cancellationToken) =>
            Task.FromResult(new NetworkEnvironmentState(false, false, "rule", []));
        public Task SelectAsync(MihomoConnectionSettings connection, string group, string selection, CancellationToken cancellationToken) =>
            Task.CompletedTask;
        public void Dispose() => onDispose();
    }
}

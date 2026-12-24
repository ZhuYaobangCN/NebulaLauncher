using NebulaLauncher.App.ViewModels;
using NebulaLauncher.Application.Catalog;
using NebulaLauncher.Application.Contracts;
using NebulaLauncher.Core.Interaction;
using NebulaLauncher.Core.Layout;
using NebulaLauncher.Core.Models;

namespace NebulaLauncher.Tests;

public sealed class ShortcutRemovalNoticeTests
{
    [Fact]
    public async Task NewShortcutRemovedByBackgroundRefreshIsReportedOnTheNextOpening()
    {
        var runtime = new RuntimeFixture(); var model = Create(runtime);
        var shortcut = Shortcut("new", "本次新发现的应用", "new-entry.lnk");
        model.Open(); model.SetCatalog(Catalog([shortcut]));
        Assert.Empty(model.MissingShortcutReferences);
        model.Hide(); runtime.MissingPaths.Add(shortcut.Target.Value); model.SetCatalog(Catalog([]));
        Assert.Equal(LauncherStage.Hidden, model.Session.Stage);
        Assert.Equal(shortcut, Assert.Single(model.MissingShortcutReferences));

        model.Open(); await model.RefreshRuntimeStateAsync();
        Assert.Contains("快捷方式入口已消失", model.Status);
        Assert.Contains(shortcut.Name, model.Status);
        Assert.Equal(shortcut, Assert.Single(runtime.LastProbe));
    }

    [Theory]
    [InlineData(LaunchTargetKind.Shortcut)]
    [InlineData(LaunchTargetKind.Executable)]
    public async Task SameIdentityReplacementUsesOnlyTheNewEntranceWithoutReportingTheFormerPath(LaunchTargetKind kind)
    {
        var previous = Shortcut("same", "旧名称", "old-entry.lnk");
        var runtime = new RuntimeFixture(); runtime.MissingPaths.Add(previous.Target.Value);
        var model = Create(runtime, [previous]);
        model.MissingShortcutReferences = [previous];
        var replacement = previous with { Name = "重新定位的应用", Target = new(kind, "replacement-entry") };
        model.SetCatalog(Catalog([replacement]));
        Assert.Empty(model.MissingShortcutReferences);

        model.Open(); await model.RefreshRuntimeStateAsync();
        Assert.DoesNotContain("快捷方式入口已消失", model.Status);
        Assert.Equal(replacement, Assert.Single(runtime.LastProbe));
        Assert.DoesNotContain(runtime.LastProbe, item => item.Target.Value == previous.Target.Value);
    }

    [Fact]
    public async Task RemovedReferencesAreDeduplicatedAndRestorationReplacesTheFormerEntrance()
    {
        var old = Shortcut("same", "旧入口", "old-entry.lnk");
        var runtime = new RuntimeFixture(); var model = Create(runtime, [old]);
        model.SetCatalog(Catalog([])); model.SetCatalog(Catalog([]));
        Assert.Equal(old, Assert.Single(model.MissingShortcutReferences));
        var restored = old with { Name = "恢复的入口", Target = new(LaunchTargetKind.Shortcut, "restored-entry.lnk") };
        model.SetCatalog(Catalog([restored])); Assert.Empty(model.MissingShortcutReferences);
        model.SetCatalog(Catalog([]));
        Assert.Equal(restored, Assert.Single(model.MissingShortcutReferences));
        runtime.MissingPaths.UnionWith([old.Target.Value, restored.Target.Value]);

        model.Open(); await model.RefreshRuntimeStateAsync();
        Assert.Contains(restored.Name, model.Status); Assert.DoesNotContain(old.Name, model.Status);
        Assert.Equal(restored, Assert.Single(runtime.LastProbe));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task HiddenApplicationOrCategoryDoesNotProduceAMissingEntranceReminder(bool hideCategory)
    {
        var shortcut = Shortcut("hidden", "已隐藏的应用", "hidden-entry.lnk");
        var row = new UserCustomization(hideCategory ? VisibilityCustomizations.CategoryKey("g") : shortcut.Id, Hidden: true);
        var runtime = new RuntimeFixture(); runtime.MissingPaths.Add(shortcut.Target.Value);
        var model = Create(runtime, [], [row]);
        model.SetCatalog(Catalog([shortcut])); model.SetCatalog(Catalog([]));
        Assert.Equal(shortcut, Assert.Single(model.MissingShortcutReferences));

        model.Open(); await model.RefreshRuntimeStateAsync();
        Assert.Empty(runtime.LastProbe); Assert.DoesNotContain("快捷方式入口已消失", model.Status);
    }

    [Fact]
    public void OnlyRemovedShortcutEntrancesAreRemembered()
    {
        var kept = Shortcut("kept", "保留", "kept-entry.lnk");
        var removed = Shortcut("removed", "移除", "removed-entry.lnk");
        var executable = new LauncherItem("exe", "程序", "g", "folder:fixture", new(LaunchTargetKind.Executable, "fixture.exe"));
        var model = Create(new(), [kept, removed, executable]);
        model.SetCatalog(Catalog([kept with { Target = new(LaunchTargetKind.Shortcut, "new-kept-entry.lnk") }]));
        Assert.Equal(removed, Assert.Single(model.MissingShortcutReferences));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task MissingNoticeUsesCustomizedCategoryVisibilityAndDisplayName(bool targetHidden)
    {
        var shortcut = Shortcut("moved", "原名称", "moved-entry.lnk");
        var runtime = new RuntimeFixture(); runtime.MissingPaths.Add(shortcut.Target.Value);
        var categories = new[] { new Category("g", "原分类", "#87CBB7"), new Category("custom:target", "目标分类", "#879BEE") };
        var rows = new[]
        {
            new UserCustomization(shortcut.Id, DisplayName: "自定义名称", CategoryId: "custom:target"),
            new UserCustomization(VisibilityCustomizations.CategoryKey(targetHidden ? "custom:target" : "g"), Hidden: true)
        };
        var model = new MainViewModel(new(categories, [shortcut]), new(), new HoneycombLayoutEngine(), new NeverLaunch(), true, rows, runtime: runtime);
        model.SetCatalog(new(categories, [])); model.Open(); await model.RefreshRuntimeStateAsync();
        if (targetHidden) { Assert.Empty(runtime.LastProbe); Assert.DoesNotContain("快捷方式入口已消失", model.Status); }
        else { Assert.Equal("自定义名称", Assert.Single(runtime.LastProbe).Name); Assert.Contains("自定义名称", model.Status); }
    }

    private static LauncherItem Shortcut(string id, string name, string path) =>
        new(id, name, "g", "folder:fixture", new(LaunchTargetKind.Shortcut, path));

    private static CatalogSnapshot Catalog(IReadOnlyList<LauncherItem> items) => new([new("g", "分类", "#87CBB7")], items);

    private static MainViewModel Create(RuntimeFixture runtime, IReadOnlyList<LauncherItem>? items = null,
        IReadOnlyList<UserCustomization>? rows = null) =>
        new(Catalog(items ?? []), new(), new HoneycombLayoutEngine(), new NeverLaunch(), true, rows, runtime: runtime);

    private sealed class NeverLaunch : IApplicationLauncher
    {
        public void Launch(LauncherItem item) => throw new InvalidOperationException("Missing-entry checks must not launch applications.");
    }

    private sealed class RuntimeFixture : IApplicationRuntime
    {
        public HashSet<string> MissingPaths { get; } = new(StringComparer.OrdinalIgnoreCase);
        public IReadOnlyList<LauncherItem> LastProbe { get; private set; } = [];
        public Task<PreparedApplication> PrepareAsync(LauncherItem item, AppLaunchOptions options, CancellationToken token) =>
            throw new InvalidOperationException("Missing-entry checks must not prepare or activate an application.");
        public Task<IReadOnlyList<ApplicationWindow>> FindWindowsAsync(string path, CancellationToken token) =>
            throw new InvalidOperationException("Missing-entry checks must not enumerate real windows.");
        public bool TryActivate(ApplicationWindow window) => throw new InvalidOperationException("Missing-entry checks must not switch windows.");
        public Task<IReadOnlySet<string>> RunningItemsAsync(IReadOnlyList<LauncherItem> items, CancellationToken token) =>
            Task.FromResult<IReadOnlySet<string>>(new HashSet<string>());
        public Task<IReadOnlyList<string>> MissingShortcutsAsync(IReadOnlyList<LauncherItem> items, CancellationToken token)
        {
            LastProbe = items.ToArray();
            return Task.FromResult<IReadOnlyList<string>>(items.Where(item => item.Target.Kind == LaunchTargetKind.Shortcut &&
                MissingPaths.Contains(item.Target.Value)).Select(item => item.Name).ToArray());
        }
    }
}

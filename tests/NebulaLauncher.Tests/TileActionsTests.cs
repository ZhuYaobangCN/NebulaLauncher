using System.Text.Json;
using NebulaLauncher.App.ViewModels;
using NebulaLauncher.Application.Catalog;
using NebulaLauncher.Application.Contracts;
using NebulaLauncher.Core.Interaction;
using NebulaLauncher.Core.Layout;
using NebulaLauncher.Core.Models;
using NebulaLauncher.Infrastructure.Windows.Persistence;

namespace NebulaLauncher.Tests;

public sealed class TileActionsTests
{
    [Fact]
    public async Task PointerEditingRebuildsOverviewWithoutExpandingOrLaunching()
    {
        var launcher = new NoLaunch(); var model = Model(launcher: launcher); model.Open();
        var category = model.Tiles.First();
        var editable = Assert.IsType<SceneTile>(model.BeginPointerEditing(category));
        Assert.NotSame(category, editable); Assert.Equal(category.Id, editable.Id);
        Assert.Equal(category.Placement, editable.Placement);
        Assert.True(model.IsEditing); Assert.Equal(LauncherStage.Overview, model.Session.Stage);
        model.Expand(category.Id); await model.ActivateAsync(editable);
        Assert.Equal(LauncherStage.Overview, model.Session.Stage); Assert.Equal(0, launcher.Attempts);
        Assert.Same(editable, model.BeginPointerEditing(editable));
    }

    [Fact]
    public async Task PointerEditingInCategoryPreservesPositionsAndSuppressesLaunch()
    {
        var launcher = new NoLaunch(); var model = Model(launcher: launcher); model.Open(); model.Expand("one");
        var application = model.Tiles.First(tile => !tile.IsCategory);
        var anchor = model.ExpansionAnchor;
        var editable = Assert.IsType<SceneTile>(model.BeginPointerEditing(application));
        Assert.NotSame(application, editable); Assert.Equal(application.Placement, editable.Placement);
        Assert.Equal(anchor, model.ExpansionAnchor); Assert.Equal("one", model.Session.ActiveCategoryId);
        Assert.Null(model.BeginPointerEditing(model.Tiles.Single(tile => tile.IsSelected)));
        await model.ActivateAsync(editable); Assert.Equal(0, launcher.Attempts);
    }

    [Fact]
    public void SearchPointerEditingUsesCustomizedCategoryAndItsSavedLayout()
    {
        var custom = new UserCustomization[] { new("a", "Alpha 自定义", "two"),
            new(LayoutCustomizations.CategoryKey("two"), Position: new(.79, .76)),
            new(LayoutCustomizations.ApplicationKey("two", "a"), Position: new(1, 0)) };
        var model = Model(custom); var saves = 0;
        model.SaveLayoutAsync = _ => { saves++; return Task.CompletedTask; };
        model.Open(); var categoryPlacement = model.Tiles.Single(tile => tile.Id == "two").Placement;
        model.Expand("two"); var original = model.Tiles.Single(tile => tile.Id == "a").Placement;
        model.Back(); Assert.True(model.SearchInitial('A')); Assert.True(model.HasKeyboardSelection);
        var source = model.Tiles.Single(tile => tile.Id == "a");
        var editable = Assert.IsType<SceneTile>(model.BeginPointerEditing(source));
        Assert.Equal("two", model.Session.ActiveCategoryId); Assert.Equal(LauncherStage.Category, model.Session.Stage);
        Assert.Null(model.Session.SearchInitial); Assert.False(model.IsSearchScene); Assert.True(model.IsEditing);
        Assert.Equal(categoryPlacement.Center, model.ExpansionAnchor); Assert.Equal(original, editable.Placement);
        Assert.Equal("two", editable.Item!.CategoryId); Assert.Equal("Alpha 自定义", editable.Name);
        Assert.False(model.HasKeyboardSelection); Assert.False(model.IsKeyboardNavigationActive); Assert.Equal(0, saves);
        Assert.DoesNotContain(model.Tiles, tile => tile.Id == "b");
        Assert.Null(model.BeginPointerEditing(source));
    }

    [Fact]
    public async Task PointerEditingRejectsStaleForgedHiddenAndPanelOwnedTiles()
    {
        var model = Model(); model.Open(); var overview = model.Tiles.First();
        Assert.Null(model.BeginPointerEditing(overview with { }));
        model.SetViewport(new(1440, 800)); Assert.Null(model.BeginPointerEditing(overview));
        var current = model.Tiles.First(); model.OpenSettings(); Assert.Null(model.BeginPointerEditing(current));
        model.CloseSettings(); model.Expand("one"); var application = model.Tiles.First(tile => !tile.IsCategory);
        var selected = model.Tiles.Single(tile => tile.IsSelected); Assert.Null(model.BeginPointerEditing(selected));
        await model.OpenApplicationSettingsAsync(application); Assert.Null(model.BeginPointerEditing(application));
        model.CloseApplicationSettings(); model.Hide(); Assert.Null(model.BeginPointerEditing(application));
        Assert.False(model.IsEditing);
    }

    [Fact]
    public async Task PointerEditingRejectsSavingWithoutChangingSearchContext()
    {
        var model = Model(); model.Open(); model.SearchInitial('A'); var application = model.Tiles.First();
        var saved = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        model.SaveCatalogAsync = _ => saved.Task;
        var creating = model.AddCategoryAsync("待保存分类");
        Assert.True(model.IsSavingLayout); Assert.Null(model.BeginPointerEditing(application));
        Assert.Equal(LauncherStage.Search, model.Session.Stage); Assert.False(model.IsEditing);
        saved.SetResult(); Assert.True(await creating);
    }

    [Fact]
    public async Task DeletionPreservesRulesUnknownFieldsAndNativeShortcutAndOffersQuickUndo()
    {
        var root = FixtureRoot(); Directory.CreateDirectory(root);
        var shortcut = Path.Combine(root, "original.lnk"); await File.WriteAllTextAsync(shortcut, "fixture shortcut, never execute");
        var original = JsonSerializer.Deserialize<UserCustomization>("""
            {"ItemId":"a","DisplayName":"Alpha 自定义","CategoryId":"two","Position":{"X":0.2,"Y":0.3},
             "NetworkRule":{"Kind":2,"Group":"PROXY","Selection":"fixture","FutureNetwork":{"enabled":true}},
             "InputRule":{"ProfileId":"english","DisplayName":"英语","ExecutablePath":"C:\\Fixture\\a.exe","FutureInput":42},
             "LaunchOptions":{"Arguments":"--fixture","RunAsAdministrator":true,"PreferExistingWindow":false,"FutureLaunch":"kept"},
             "FutureItem":{"nested":true}}
            """)!;
        var catalog = Catalog() with { Items = Catalog().Items.Select(item => item.Id == "a" ?
            item with { Target = new(LaunchTargetKind.Shortcut, shortcut) } : item).ToArray() };
        var saved = new List<UserCustomization>(); var model = Model([original], catalog);
        model.SaveLayoutAsync = rows => { saved.AddRange(rows); return Task.CompletedTask; };
        model.Open(); model.SearchInitial('A'); await model.OpenApplicationSettingsAsync(model.Tiles.Single(tile => tile.Id == "a"));
        Assert.True(model.CanDeleteApplication); Assert.True(await model.DeleteApplicationAsync());
        Assert.False(model.IsApplicationSettingsOpen); Assert.False(model.CanDeleteApplication);
        Assert.Equal(LauncherStage.Search, model.Session.Stage); Assert.Equal('A', model.Session.SearchInitial);
        Assert.DoesNotContain(model.Tiles, tile => tile.Id == "a");
        Assert.Equal(JsonSerializer.Serialize(original with { Hidden = true }), JsonSerializer.Serialize(Assert.Single(saved)));
        Assert.Equal("fixture shortcut, never execute", await File.ReadAllTextAsync(shortcut));
        Assert.True(model.ShowQuickUndo); Assert.True(model.CanUndoLayout);
        Assert.True(await model.UndoLayoutAsync()); Assert.Contains(model.Tiles, tile => tile.Id == "a");
        Assert.Equal(JsonSerializer.Serialize(original), JsonSerializer.Serialize(saved.Last()));
    }

    [Fact]
    public async Task DeletionFailureRetainsEditorVisibilityAndNoHistoryThenAllowsRetry()
    {
        var model = Model(); model.Open(); model.Expand("one");
        var application = model.Tiles.Single(tile => tile.Id == "a");
        await model.OpenApplicationSettingsAsync(application); model.SaveLayoutAsync = _ => throw new IOException("fixture disk failure");
        Assert.False(await model.DeleteApplicationAsync()); Assert.True(model.IsApplicationSettingsOpen);
        Assert.True(model.CanDeleteApplication); Assert.Contains(application, model.Tiles); Assert.Empty(model.HiddenEntries);
        Assert.False(model.ShowQuickUndo); Assert.False(model.IsSavingLayout); Assert.Contains("未保存", model.Status);
        model.SaveLayoutAsync = _ => Task.CompletedTask;
        Assert.True(await model.DeleteApplicationAsync()); Assert.False(model.IsApplicationSettingsOpen);
        Assert.Single(model.HiddenEntries); Assert.True(model.CanUndoLayout);
    }

    [Fact]
    public async Task DeletionRequiresLiveVisibleApplicationEditorAndBlocksDuplicatesWhileSaving()
    {
        var model = Model(); Assert.False(model.CanDeleteApplication); Assert.False(await model.DeleteApplicationAsync());
        model.Open(); Assert.False(await model.DeleteApplicationAsync()); model.Expand("one");
        await model.OpenApplicationSettingsAsync(model.Tiles.Single(tile => tile.Id == "a"));
        var saved = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously); var writes = 0;
        model.SaveLayoutAsync = _ => { writes++; return saved.Task; };
        var deleting = model.DeleteApplicationAsync();
        Assert.True(model.IsSavingLayout); Assert.False(model.CanDeleteApplication);
        Assert.False(await model.DeleteApplicationAsync()); model.CloseApplicationSettings(); Assert.True(model.IsApplicationSettingsOpen);
        saved.SetResult(); Assert.True(await deleting); Assert.Equal(1, writes); Assert.False(model.IsApplicationSettingsOpen);
        Assert.False(await model.DeleteApplicationAsync());
    }

    [Fact]
    public async Task LateDeletionKeepsHiddenLauncherClosedAndHistoryAvailableLater()
    {
        var model = Model(); model.Open(); model.Expand("one");
        await model.OpenApplicationSettingsAsync(model.Tiles.Single(tile => tile.Id == "a"));
        var saved = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        model.SaveLayoutAsync = _ => saved.Task; var deleting = model.DeleteApplicationAsync(); model.Hide();
        saved.SetResult(); Assert.True(await deleting); Assert.Equal(LauncherStage.Hidden, model.Session.Stage);
        Assert.False(model.IsApplicationSettingsOpen); Assert.False(model.ShowQuickUndo);
        model.Open(); Assert.False(model.ShowQuickUndo); model.OpenSettings(); Assert.True(model.CanUndoLayout);
        Assert.Single(model.HiddenEntries);
    }

    [Fact]
    public async Task LateDeletionCannotCloseNewEditorAfterRefreshAndSaveNotifications()
    {
        var model = Model(); model.Open(); model.Expand("one");
        await model.OpenApplicationSettingsAsync(model.Tiles.Single(tile => tile.Id == "a"));
        var saved = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        model.SaveLayoutAsync = _ => saved.Task; var deleting = model.DeleteApplicationAsync();
        model.SetCatalog(Catalog()); Assert.False(model.IsApplicationSettingsOpen); model.Expand("one");
        Task<bool>? opening = null;
        model.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(MainViewModel.IsSavingLayout) && !model.IsSavingLayout)
            {
                model.Expand("one");
                opening = model.OpenApplicationSettingsAsync(model.Tiles.Single(tile => tile.Id == "b"));
            }
        };
        saved.SetResult(); Assert.True(await deleting); Assert.NotNull(opening); Assert.True(await opening);
        Assert.True(model.IsApplicationSettingsOpen); Assert.Equal("Beta", model.ApplicationSettingsName);
        Assert.True(model.CanDeleteApplication); Assert.DoesNotContain(model.Tiles, tile => tile.Id == "a");
    }

    [Fact]
    public async Task DeleteActionNotificationsFollowEditorAndSaveTransitions()
    {
        var model = Model(); var snapshots = new List<bool>();
        model.PropertyChanged += (_, args) => { if (args.PropertyName == nameof(MainViewModel.CanDeleteApplication)) snapshots.Add(model.CanDeleteApplication); };
        model.Open(); model.Expand("one"); await model.OpenApplicationSettingsAsync(model.Tiles.Single(tile => tile.Id == "a"));
        Assert.True(snapshots.Last());
        var saved = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        model.SaveLayoutAsync = _ => saved.Task; var deleting = model.DeleteApplicationAsync(); Assert.False(snapshots.Last());
        saved.SetException(new IOException("fixture")); Assert.False(await deleting); Assert.True(snapshots.Last());
        model.CloseApplicationSettings(); Assert.False(snapshots.Last());
    }

    [Fact]
    public async Task DeletionSurvivesPersistenceReloadAndCatalogRefreshWithoutLosingOriginal()
    {
        var path = Path.Combine(FixtureRoot(), "launcher.db");
        var store = new SqliteLauncherStore(path); await store.InitializeAsync();
        var catalog = Catalog(); await store.SaveCatalogAsync(catalog);
        var model = Model(); model.SaveLayoutAsync = rows => store.SaveCustomizationsAsync(rows);
        model.Open(); model.Expand("one"); await model.OpenApplicationSettingsAsync(model.Tiles.Single(tile => tile.Id == "a"));
        Assert.True(await model.DeleteApplicationAsync());
        var reopened = new SqliteLauncherStore(path); await reopened.InitializeAsync();
        var reloadedCatalog = await reopened.LoadCatalogAsync();
        Assert.Contains(reloadedCatalog.Items, item => item.Id == "a");
        var settings = new LauncherSettings { Sources = [new("fixture", "fixture", "", "one")] };
        var refreshed = await new LauncherCatalogService(reopened, new FixedDiscovery(catalog.Items))
            .RefreshAsync(reloadedCatalog, settings);
        var custom = await reopened.LoadCustomizationsAsync();
        Assert.True(Assert.Single(custom).Hidden); Assert.Contains(refreshed.Catalog.Items, item => item.Id == "a");
        var restored = Model(custom, refreshed.Catalog); restored.Open(); restored.Expand("one");
        Assert.DoesNotContain(restored.Tiles, tile => tile.Id == "a"); Assert.Single(restored.HiddenEntries);
        restored.OpenSettings(); Assert.True(await restored.RestoreEntryAsync(Assert.Single(restored.HiddenEntries)));
        Assert.Contains(restored.Tiles, tile => tile.Id == "a");
    }

    private static CatalogSnapshot Catalog() => new([new("one", "办公", "#73A6BB"), new("two", "游戏", "#79BDAD")],
        [new("a", "Alpha", "one", "fixture", new(LaunchTargetKind.Executable, @"C:\Fixture\a.exe")),
         new("b", "Beta", "one", "fixture", new(LaunchTargetKind.Executable, @"C:\Fixture\b.exe")),
         new("g", "Alpha Game", "two", "fixture", new(LaunchTargetKind.Executable, @"C:\Fixture\g.exe"))]);
    private static MainViewModel Model(IReadOnlyList<UserCustomization>? custom = null, CatalogSnapshot? catalog = null, NoLaunch? launcher = null) =>
        new(catalog ?? Catalog(), new(), new HoneycombLayoutEngine(), launcher ?? new NoLaunch(), true, custom);
    private static string FixtureRoot() => Path.GetFullPath(Path.Combine(Environment.GetEnvironmentVariable("NEBULA_TEST_ROOT") ?? "work/test-data", "tile-actions-" + Guid.NewGuid().ToString("N")));
    private sealed class NoLaunch : IApplicationLauncher
    {
        public int Attempts { get; private set; }
        public void Launch(LauncherItem item) { Attempts++; throw new InvalidOperationException("Tile action fixtures must not launch targets."); }
    }
    private sealed class FixedDiscovery(IReadOnlyList<LauncherItem> items) : IApplicationDiscovery
    {
        public Task<DiscoveryResult> DiscoverAsync(IReadOnlyList<ApplicationSource> sources, CancellationToken cancellationToken = default) =>
            Task.FromResult(new DiscoveryResult(items, []));
    }
}

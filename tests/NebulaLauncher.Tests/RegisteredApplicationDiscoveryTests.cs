using System.Text.Json;
using Microsoft.Data.Sqlite;
using NebulaLauncher.Application.Catalog;
using NebulaLauncher.Application.Contracts;
using NebulaLauncher.Core.Models;
using NebulaLauncher.Infrastructure.Windows.Discovery;
using NebulaLauncher.Infrastructure.Windows.Persistence;
using NebulaLauncher.Infrastructure.Windows.Shell;

namespace NebulaLauncher.Tests;

public sealed class RegisteredApplicationDiscoveryTests
{
    private const string FirstAppId = "Example.Chat_abc123!Chat";
    private const string SecondAppId = "Example.Editor_abc123!Editor";

    [Fact]
    public async Task RegisteredAppsAreDiscoveredWithoutStartMenuFilesAndUseExistingCategories()
    {
        using var worker = new ShellStaWorker();
        var folders = new FolderFixture(new([], []));
        var discovery = new WindowsApplicationDiscovery(folders, worker, _ =>
            [new(FirstAppId, "ChatGPT"), new(SecondAppId, "Microsoft Word")]);

        var result = await discovery.DiscoverAsync([]);

        Assert.Empty(result.Warnings);
        Assert.Equal(2, result.Items.Count);
        Assert.All(result.Items, item =>
        {
            Assert.Equal(RegisteredApplicationIdentity.SourceId, item.SourceId);
            Assert.Equal(LaunchTargetKind.ShellItem, item.Target.Kind);
            Assert.True(RegisteredApplicationIdentity.TryGetAppId(item.Target, out _));
        });
        Assert.Equal(FunctionalCategories.Office, result.Items.Single(item => item.Name == "Microsoft Word").CategoryId);
        Assert.Contains(RegisteredApplicationIdentity.SourceId, result.RefreshedSourceIds!);
        Assert.Single(folders.Requests);
        Assert.Empty(folders.Requests[0]);
    }

    [Fact]
    public async Task AppIdDeduplicatesCaseVariantsButNotUnrelatedApplicationsWithTheSameName()
    {
        using var worker = new ShellStaWorker();
        var discovery = new WindowsApplicationDiscovery(new FolderFixture(new([], [])), worker, _ =>
            [new(FirstAppId, "同名应用"), new(FirstAppId.ToUpperInvariant(), "同名应用"), new(SecondAppId, "同名应用")]);

        var result = await discovery.DiscoverAsync([]);

        Assert.Equal(2, result.Items.Count);
        Assert.Equal(2, result.Items.Select(item => item.Id).Distinct(StringComparer.Ordinal).Count());
        Assert.Equal(RegisteredApplicationIdentity.ItemId(FirstAppId), RegisteredApplicationIdentity.ItemId(FirstAppId.ToUpperInvariant()));
    }

    [Fact]
    public async Task InvalidAndOrdinaryDesktopIdentitiesDoNotCreateUnsafeOrDuplicateShellEntrances()
    {
        using var worker = new ShellStaWorker();
        var discovery = new WindowsApplicationDiscovery(new FolderFixture(new([], [])), worker, _ =>
            [new("Ordinary.Desktop.App", "普通桌面应用"), new("Example_bad!App --argument", "带参数"),
             new("Example_bad!../App", "目录表达式"), new("Example_bad!", "缺少应用名"),
             new(FirstAppId, ""), new(SecondAppId, "未知但有效的应用")]);

        var item = Assert.Single((await discovery.DiscoverAsync([])).Items);

        Assert.Equal("未知但有效的应用", item.Name);
        Assert.Equal(FunctionalCategories.Other, item.CategoryId);
        Assert.Null(item.Target.Arguments);
        Assert.Null(item.Target.WorkingDirectory);
        Assert.False(item.Target.RunAsAdministrator);
        Assert.True(RegisteredApplicationIdentity.TryGetAppId(item.Target, out var appId));
        Assert.Equal(SecondAppId, appId);
    }

    [Fact]
    public async Task ExistingFileEntrancesWinByAppIdWhileDifferentShortcutArgumentsArePreserved()
    {
        using var worker = new ShellStaWorker();
        var first = FileItem("first", "聊天入口", "--profile first");
        var second = FileItem("second", "聊天工作入口", "--profile work");
        var exclusion = new DiscoveryExclusion("auxiliary", "帮助", "文档入口");
        var folders = new FolderFixture(new([first, second], [], [exclusion]));
        var discovery = new WindowsApplicationDiscovery(folders, worker,
            _ => [new(FirstAppId, "ChatGPT"), new(SecondAppId, "编辑器")],
            item => item.Id is "first" or "second" ? FirstAppId : null);

        var result = await discovery.DiscoverAsync([new("folder", "目录", @"X:\Fixture", FunctionalCategories.Other)]);

        Assert.Equal(3, result.Items.Count);
        Assert.Contains(first, result.Items);
        Assert.Contains(second, result.Items);
        Assert.DoesNotContain(result.Items, item => item.Id == RegisteredApplicationIdentity.ItemId(FirstAppId));
        Assert.Contains(result.Items, item => item.Id == RegisteredApplicationIdentity.ItemId(SecondAppId));
        Assert.Equal(exclusion, Assert.Single(result.Exclusions!));
        Assert.Equal("folder", Assert.Single(folders.Requests[0]).Id);
    }

    [Fact]
    public async Task PreviouslyRegisteredIdentitySurvivesWhenAFileEntranceAppearsLater()
    {
        using var worker = new ShellStaWorker();
        var previous = RegisteredItem(FirstAppId, "旧注册名称");
        var file = FileItem("new-file-identity", "新菜单入口");
        var discovery = new WindowsApplicationDiscovery(new FolderFixture(new([file], [])), worker,
            _ => [new(FirstAppId, "新注册名称")], _ => FirstAppId, () => [previous]);

        var result = await discovery.DiscoverAsync([]);

        var item = Assert.Single(result.Items);
        Assert.Equal(previous.Id, item.Id);
        Assert.Equal(previous.Target, item.Target);
        Assert.Equal(previous.SourceId, item.SourceId);
    }

    [Fact]
    public async Task RemovedFolderSourceKeepsItsOldAppIdentityWithoutAddingARegisteredDuplicate()
    {
        using var worker = new ShellStaWorker();
        var store = await CreateStoreAsync();
        var previous = FileItem("removed-source-file", "保留的菜单入口") with { SourceId = "removed-source" };
        var discovery = new WindowsApplicationDiscovery(new FolderFixture(new([], [])), worker,
            _ => [new(FirstAppId, "同一个注册应用")], _ => FirstAppId,
            previousItems: () => [previous], customizationStore: store);

        var result = await new LauncherCatalogService(store, discovery).RefreshAsync(new([], [previous]), new());

        Assert.Empty(result.Warnings);
        Assert.Equal(previous, Assert.Single(result.Catalog.Items));
        Assert.Equal(previous, Assert.Single((await store.LoadCatalogAsync()).Items));
    }

    [Fact]
    public async Task UnavailableFolderSourceKeepsCachedAppWithoutAddingARegisteredDuplicate()
    {
        using var worker = new ShellStaWorker();
        var store = await CreateStoreAsync();
        var previous = FileItem("unavailable-source-file", "暂时不可读的菜单入口");
        var warning = "fixture folder temporarily unavailable";
        var discovery = new WindowsApplicationDiscovery(new FolderFixture(new([], [warning])), worker,
            _ => [new(FirstAppId, "同一个注册应用")], _ => FirstAppId,
            previousItems: () => [previous], customizationStore: store);
        var settings = new LauncherSettings { Sources = [new(previous.SourceId, "菜单目录", @"X:\Fixture", FunctionalCategories.Other)] };

        var result = await new LauncherCatalogService(store, discovery).RefreshAsync(new([], [previous]), settings);

        Assert.Equal(warning, Assert.Single(result.Warnings));
        Assert.Equal(previous, Assert.Single(result.Catalog.Items));
        Assert.Equal(previous, Assert.Single((await store.LoadCatalogAsync()).Items));
    }

    [Fact]
    public async Task FilteredButCustomizedFileKeepsItsOwnIdentityAndDoesNotGainARegisteredDuplicate()
    {
        using var worker = new ShellStaWorker();
        var store = await CreateStoreAsync();
        var previous = FileItem("customized-filtered-file", "人工保留入口");
        var customization = new UserCustomization(previous.Id, "我的名称", Hidden: true,
            NetworkRule: new(NetworkConditionKind.ProxyOff));
        await store.SaveCustomizationAsync(customization);
        var exclusion = new DiscoveryExclusion(previous.Id, previous.Name, "fixture exclusion");
        var discovery = new WindowsApplicationDiscovery(new FolderFixture(new([], [], [exclusion])), worker,
            _ => [new(FirstAppId, "同一个注册应用")], _ => FirstAppId,
            previousItems: () => [previous], customizationStore: store);
        var settings = new LauncherSettings { Sources = [new(previous.SourceId, "菜单目录", @"X:\Fixture", FunctionalCategories.Other)] };

        var result = await new LauncherCatalogService(store, discovery).RefreshAsync(new([], [previous]), settings);

        Assert.Empty(result.Warnings);
        Assert.Equal(exclusion, Assert.Single(result.Exclusions));
        Assert.Equal(previous, Assert.Single(result.Catalog.Items));
        Assert.Equal(customization, Assert.Single(await store.LoadCustomizationsAsync()));
        Assert.Equal(previous, Assert.Single((await store.LoadCatalogAsync()).Items));
    }

    [Fact]
    public async Task RenamingRegisteredMetadataDoesNotChangeIdentityOrLaunchTarget()
    {
        using var worker = new ShellStaWorker();
        var name = "旧名称";
        var discovery = new WindowsApplicationDiscovery(new FolderFixture(new([], [])), worker,
            _ => [new(FirstAppId, name)]);

        var first = Assert.Single((await discovery.DiscoverAsync([])).Items);
        name = "商店更新后的名称";
        var second = Assert.Single((await discovery.DiscoverAsync([])).Items);

        Assert.Equal(first.Id, second.Id);
        Assert.Equal(first.Target, second.Target);
        Assert.NotEqual(first.Name, second.Name);
    }

    [Fact]
    public async Task SuccessfulRefreshRemovesMissingUncustomizedRegisteredAppsButKeepsUnscannedSources()
    {
        using var worker = new ShellStaWorker();
        var store = await CreateStoreAsync();
        var old = RegisteredItem(FirstAppId, "已卸载应用");
        var retained = FileItem("unselected", "已移除的扫描目录入口") with { SourceId = "old-folder" };
        var discovery = new WindowsApplicationDiscovery(new FolderFixture(new([], [])), worker, _ => []);
        var result = await new LauncherCatalogService(store, discovery).RefreshAsync(new([], [old, retained]), new());

        Assert.Empty(result.Warnings);
        Assert.Equal(retained, Assert.Single(result.Catalog.Items));
        Assert.Equal(retained, Assert.Single((await store.LoadCatalogAsync()).Items));
    }

    [Fact]
    public async Task UnavailableRegisteredInventoryWarnsAndPreservesCachedApplications()
    {
        using var worker = new ShellStaWorker();
        var store = await CreateStoreAsync();
        var old = RegisteredItem(FirstAppId, "缓存入口");
        var discovery = new WindowsApplicationDiscovery(new FolderFixture(new([], [])), worker,
            _ => throw new InvalidOperationException("fixture inventory unavailable"));

        var result = await new LauncherCatalogService(store, discovery).RefreshAsync(new([], [old]), new());

        Assert.NotEmpty(result.Warnings);
        Assert.Equal(old, Assert.Single(result.Catalog.Items));
        Assert.Equal(old, Assert.Single((await store.LoadCatalogAsync()).Items));
    }

    [Fact]
    public async Task UninstalledCustomizedApplicationRetainsItsIdentityAndRulesForRestoration()
    {
        using var worker = new ShellStaWorker();
        var store = await CreateStoreAsync();
        var old = RegisteredItem(FirstAppId, "暂时已卸载");
        var customization = new UserCustomization(old.Id, "我的应用", Hidden: true,
            NetworkRule: new(NetworkConditionKind.ProxyOff));
        await store.SaveCustomizationAsync(customization);
        var discovery = new WindowsApplicationDiscovery(new FolderFixture(new([], [])), worker, _ => []);

        var result = await new LauncherCatalogService(store, discovery).RefreshAsync(new([], [old]), new());

        Assert.Empty(result.Warnings);
        Assert.Equal(old, Assert.Single(result.Catalog.Items));
        Assert.Equal(customization, Assert.Single(await store.LoadCustomizationsAsync()));
    }

    [Fact]
    public async Task CancellationDuringRegisteredEnumerationPropagatesWithoutSavingAPartialCatalog()
    {
        using var worker = new ShellStaWorker();
        using var cancellation = new CancellationTokenSource();
        var store = await CreateStoreAsync();
        var old = RegisteredItem(FirstAppId, "已有应用");
        var initial = new CatalogSnapshot([], [old]);
        await store.SaveCatalogAsync(initial);
        var discovery = new WindowsApplicationDiscovery(new FolderFixture(new([FileItem("new", "新入口")], [])), worker, token =>
        {
            cancellation.Cancel();
            token.ThrowIfCancellationRequested();
            return [];
        });

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => new LauncherCatalogService(store, discovery)
            .RefreshAsync(initial, new(), cancellation.Token));

        Assert.Equal(old, Assert.Single((await store.LoadCatalogAsync()).Items));
    }

    [Fact]
    public async Task RefreshAndRestartPreserveManualNameCategoryVisibilityAndUnknownApplicationSettings()
    {
        using var worker = new ShellStaWorker();
        var database = Path.Combine(CreateTestDirectory(), "launcher.db");
        var store = new SqliteLauncherStore(database);
        await store.InitializeAsync();
        var old = RegisteredItem(FirstAppId, "原名称");
        var category = new Category("custom:personal", "我的分类", "#AABBCC");
        var custom = JsonSerializer.Deserialize<UserCustomization>("""
            {"ItemId":"placeholder","DisplayName":"我的命名","CategoryId":"custom:personal","Hidden":true,
             "NetworkRule":{"Kind":1,"FutureNetwork":{"keep":7}},
             "InputRule":{"ProfileId":"fixture:english","DisplayName":"固定英文","FutureInput":true},
             "LaunchOptions":{"PreferExistingWindow":false,"FutureLaunch":"keep"},
             "CustomIconPath":"shortcuts/icons/custom/fixture.png","FutureApplication":{"version":3}}
            """)! with { ItemId = old.Id };
        await store.SaveCustomizationAsync(custom);
        var settings = new LauncherSettings();
        var inventory = new WindowsApplicationDiscovery(new FolderFixture(new([], [])), worker,
            _ => [new(FirstAppId, "新扫描名称")]);

        await new LauncherCatalogService(store, inventory).RefreshAsync(new([category], [old]), settings);
        var restarted = new SqliteLauncherStore(database);
        await restarted.InitializeAsync();
        var saved = Assert.Single(await restarted.LoadCustomizationsAsync());
        var catalog = await restarted.LoadCatalogAsync();
        Assert.Empty(CatalogProjector.Apply(catalog, [saved]).Items);
        var visible = Assert.Single(CatalogProjector.Apply(catalog, [saved with { Hidden = false }]).Items);
        Assert.Equal(old.Id, visible.Id);
        Assert.Equal("我的命名", visible.Name);
        Assert.Equal(category.Id, visible.CategoryId);
        Assert.Equal(custom.CustomIconPath, saved.CustomIconPath);
        Assert.Equal(NetworkConditionKind.ProxyOff, saved.NetworkRule!.Kind);
        Assert.Equal(7, saved.NetworkRule.AdditionalData!["FutureNetwork"].GetProperty("keep").GetInt32());
        Assert.Equal("fixture:english", saved.InputRule!.ProfileId);
        Assert.True(saved.InputRule.AdditionalData!["FutureInput"].GetBoolean());
        Assert.False(saved.LaunchOptions!.PreferExistingWindow);
        Assert.Equal("keep", saved.LaunchOptions.AdditionalData!["FutureLaunch"].GetString());
        Assert.Equal(3, saved.AdditionalData!["FutureApplication"].GetProperty("version").GetInt32());
        using var connection = new SqliteConnection($"Data Source={database};Pooling=False");
        await connection.OpenAsync();
        using var command = connection.CreateCommand();
        command.CommandText = "PRAGMA user_version";
        Assert.Equal(1L, command.ExecuteScalar());
    }

    private static LauncherItem RegisteredItem(string appId, string name) => new(
        RegisteredApplicationIdentity.ItemId(appId), name, FunctionalCategories.Other,
        RegisteredApplicationIdentity.SourceId, RegisteredApplicationIdentity.CreateTarget(appId));

    private static LauncherItem FileItem(string id, string name, string? arguments = null) => new(
        id, name, FunctionalCategories.Other, "folder", new(LaunchTargetKind.Shortcut, $@"X:\Fixture\{id}.lnk", arguments));

    private static async Task<SqliteLauncherStore> CreateStoreAsync()
    {
        var store = new SqliteLauncherStore(Path.Combine(CreateTestDirectory(), "launcher.db"));
        await store.InitializeAsync();
        return store;
    }

    private static string CreateTestDirectory()
    {
        var root = Environment.GetEnvironmentVariable("NEBULA_TEST_ROOT") ?? Path.Combine(AppContext.BaseDirectory, "test-data");
        var directory = Path.Combine(root, "registered-applications", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        return directory;
    }

    private sealed class FolderFixture(DiscoveryResult result) : IApplicationDiscovery
    {
        public List<IReadOnlyList<ApplicationSource>> Requests { get; } = [];

        public Task<DiscoveryResult> DiscoverAsync(IReadOnlyList<ApplicationSource> sources, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Requests.Add(sources);
            return Task.FromResult(result);
        }
    }
}

using System.IO.Compression;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using NebulaLauncher.App.ViewModels;
using NebulaLauncher.Application.Catalog;
using NebulaLauncher.Application.Contracts;
using NebulaLauncher.Core.Layout;
using NebulaLauncher.Core.Models;
using NebulaLauncher.Infrastructure.Windows.Persistence;
using NebulaLauncher.Infrastructure.Windows.Shell;

namespace NebulaLauncher.Tests;

public sealed class BackupMigrationTests
{
    [Fact]
    public async Task ExportAndMigrationKeepLinksIconsIdentitiesArgumentsAndRulesWithoutCopyingPrograms()
    {
        var root = Root(); var migrated = Path.Combine(root, "migrated"); using var worker = new ShellStaWorker();
        var executable = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe");
        var source = Path.Combine(root, "source.lnk"); await worker.RunAsync(() => { WindowsShortcutInspector.CreateLink(source, new(executable, "/select,example", WorkingDirectory: root)); return true; });
        var original = await File.ReadAllBytesAsync(source); var provider = new WindowsApplicationIconProvider(worker, Path.Combine(root, "cache"));
        var store = new SqliteLauncherStore(Path.Combine(migrated, "test.db")); await store.InitializeAsync();
        var service = new ZipLauncherBackup(worker, provider, migrated, store);
        var row = new UserCustomization("a", Hidden: true, NetworkRule: new(NetworkConditionKind.ProxyOff), InputRule: new("profile", "English"))
        { LaunchOptions = new() { Arguments = "--custom", AdditionalData = new() { ["future"] = JsonSerializer.SerializeToElement(18) } } };
        var snapshot = new LauncherBackupSnapshot(new([new("custom:g", "游戏", "#73A6BB")], [new("a", "Explorer", "custom:g", "installed", new(LaunchTargetKind.Shortcut, source))]),
            [row, new(LayoutCustomizations.ApplicationKey("custom:g", "a"), Position: new(2, 3))]);
        var archivePath = Path.Combine(root, "backup.zip"); Assert.Empty(await service.ExportAsync(archivePath, snapshot, default));
        Assert.Equal(original, await File.ReadAllBytesAsync(source));
        using (var zip = ZipFile.OpenRead(archivePath)) Assert.All(zip.Entries, e => Assert.True(e.FullName == "manifest.json" || e.FullName.EndsWith(".lnk") || e.FullName.EndsWith(".ico")));
        var preview = await service.InspectAsync(archivePath, default); Assert.Single(preview.Manifest.Links); File.Delete(source);
        var result = await service.ImportAsync(preview, new(CatalogSnapshot.Empty, []), default); var item = Assert.Single(result.Snapshot.Catalog.Items);
        Assert.Equal("a", item.Id); Assert.Equal("manual", item.SourceId); Assert.StartsWith(Path.Combine(migrated, "shortcuts"), item.Target.Value);
        var metadata = await worker.RunAsync(() => WindowsShortcutInspector.Read(item.Target.Value));
        Assert.Equal(executable, metadata.TargetPath, ignoreCase: true); Assert.Equal("/select,example", metadata.Arguments); Assert.Equal(root, metadata.WorkingDirectory);
        Assert.StartsWith(Path.Combine(migrated, "shortcuts", "icons"), metadata.IconPath); Assert.True(File.Exists(metadata.IconPath));
        var saved = (await store.LoadCustomizationsAsync()).Single(c => c.ItemId == "a"); Assert.True(saved.Hidden); Assert.Equal(row.NetworkRule, saved.NetworkRule); Assert.Equal(row.InputRule, saved.InputRule);
        Assert.Equal(18, saved.LaunchOptions!.AdditionalData!["future"].GetInt32()); Assert.Equal(item.Target.Value, Assert.Single((await store.LoadCatalogAsync()).Items).Target.Value);
    }

    [Fact]
    public void MergeKeepsExistingEntriesAndRulesAndRenamesConflictingNondefaultCategories()
    {
        var current = new LauncherBackupSnapshot(new([new("custom:old", "游戏", "#73A6BB")], [new("a", "Current", "custom:old", "manual", new(LaunchTargetKind.Executable, "current.exe"))]), []);
        var incoming = new LauncherBackupSnapshot(new([new("custom:new", "游戏", "#73A6BB")], [new("a", "Incoming", "custom:new", "installed", new(LaunchTargetKind.Executable, "incoming.exe")),
            new("b", "New", "custom:new", "installed", new(LaunchTargetKind.Executable, "new.exe"))]), [new("a", CategoryId: "custom:new", NetworkRule: new(NetworkConditionKind.ProxyOff)), new("b", Hidden: true)]);
        var result = BackupCatalogMerge.Merge(current, incoming); Assert.Equal(1, result.Added); Assert.Equal(1, result.Kept);
        Assert.Equal("Current", result.Snapshot.Catalog.Items[0].Name); Assert.DoesNotContain(result.Snapshot.Customizations, c => c.ItemId == "a");
        Assert.Single(result.Warnings); Assert.Equal("游戏（导入 1）", result.Snapshot.Catalog.Categories[1].Name); Assert.True(Assert.Single(result.Snapshot.Customizations).Hidden);
    }

    [Theory]
    [InlineData("traversal")]
    [InlineData("duplicate")]
    [InlineData("future")]
    public async Task InvalidArchivesAreRejectedBeforeAnyImport(string kind)
    {
        var root = Root(); var file = Path.Combine(root, "invalid.zip");
        using (var zip = ZipFile.Open(file, ZipArchiveMode.Create))
        {
            var manifest = new BackupManifest(kind == "future" ? 2 : 1, CatalogSnapshot.Empty, [], [], []);
            using (var output = zip.CreateEntry("manifest.json").Open()) JsonSerializer.Serialize(output, manifest);
            if (kind == "traversal") zip.CreateEntry("../outside.exe");
            if (kind == "duplicate") zip.CreateEntry("manifest.json");
        }
        using var worker = new ShellStaWorker(); var store = new SqliteLauncherStore(Path.Combine(root, "test.db")); await store.InitializeAsync();
        var service = new ZipLauncherBackup(worker, new NoIcons(), root, store);
        await Assert.ThrowsAsync<InvalidDataException>(() => service.InspectAsync(file, default)); Assert.Empty((await store.LoadCatalogAsync()).Items); Assert.False(Directory.Exists(Path.Combine(root, "shortcuts")));
    }

    [Fact]
    public async Task PreviewHashChangeIsRejectedAndExistingDataStaysIntact()
    {
        var root = Root(); using var worker = new ShellStaWorker(); var store = new SqliteLauncherStore(Path.Combine(root, "test.db")); await store.InitializeAsync();
        var service = new ZipLauncherBackup(worker, new NoIcons(), root, store); var file = Path.Combine(root, "backup.zip");
        await service.ExportAsync(file, new(CatalogSnapshot.Empty, []), default); var preview = await service.InspectAsync(file, default);
        using (var stream = new FileStream(file, FileMode.Append)) stream.WriteByte(1);
        await Assert.ThrowsAsync<InvalidDataException>(() => service.ImportAsync(preview, new(CatalogSnapshot.Empty, []), default));
        Assert.Empty((await store.LoadCatalogAsync()).Items);
    }

    [Theory]
    [InlineData("accent-null")]
    [InlineData("accent-text")]
    [InlineData("accent-short")]
    [InlineData("accent-nonhex")]
    [InlineData("item-null")]
    [InlineData("item-empty")]
    [InlineData("item-control")]
    [InlineData("override-empty")]
    [InlineData("override-control")]
    public async Task InvalidPresentationDataIsRejectedBeforePreviewOrPersistence(string kind)
    {
        var root = Root(); var file = Path.Combine(root, "invalid-presentation.zip");
        var category = new Category("g", "组", "#73A6BB");
        category = kind switch
        {
            "accent-null" => category with { Accent = null! }, "accent-text" => category with { Accent = "invalid" },
            "accent-short" => category with { Accent = "#ABC" }, "accent-nonhex" => category with { Accent = "#１２３４５６" }, _ => category
        };
        var name = kind switch { "item-null" => null!, "item-empty" => "  ", "item-control" => "App\0", _ => "应用" };
        var customization = new UserCustomization("a", DisplayName: kind switch { "override-empty" => " ", "override-control" => "App\n", _ => null });
        var snapshot = new LauncherBackupSnapshot(new([category], [new("a", name, "g", "manual", new(LaunchTargetKind.Executable, "fixture.exe"))]), [customization]);
        Assert.Throws<InvalidDataException>(() => BackupCatalogMerge.Merge(new(CatalogSnapshot.Empty, []), snapshot));
        using (var zip = ZipFile.Open(file, ZipArchiveMode.Create))
        using (var output = zip.CreateEntry("manifest.json").Open())
            JsonSerializer.Serialize(output, new BackupManifest(1, snapshot.Catalog, snapshot.Customizations, [], []));
        using var worker = new ShellStaWorker(); var store = new SqliteLauncherStore(Path.Combine(root, "test.db")); await store.InitializeAsync();
        var service = new ZipLauncherBackup(worker, new NoIcons(), root, store);
        await Assert.ThrowsAsync<InvalidDataException>(() => service.InspectAsync(file, default));
        Assert.Empty((await store.LoadCatalogAsync()).Items); Assert.Empty(await store.LoadCustomizationsAsync());
        Assert.False(Directory.Exists(Path.Combine(root, "shortcuts")));
    }

    [Fact]
    public void ValidPresentationDataPreservesUnicodeNamesLowercaseColorsAndUnknownOverrides()
    {
        var extra = new Dictionary<string, JsonElement> { ["future"] = JsonSerializer.SerializeToElement(new { marker = 7 }) };
        var snapshot = new LauncherBackupSnapshot(new([new("g", "🎮游戏", "#73a6bb")],
            [new("a", "①应用🎮", "g", "manual", new(LaunchTargetKind.Executable, "fixture.exe"))]),
            [new("a", "［自选名称］") { AdditionalData = extra }]);
        var result = BackupCatalogMerge.Merge(new(CatalogSnapshot.Empty, []), snapshot);
        Assert.Equal(snapshot.Catalog.Categories, result.Snapshot.Catalog.Categories);
        Assert.Equal(snapshot.Catalog.Items, result.Snapshot.Catalog.Items);
        Assert.Equal(7, Assert.Single(result.Snapshot.Customizations).AdditionalData!["future"].GetProperty("marker").GetInt32());
    }

    [Fact]
    public async Task FailedSnapshotTransactionRollsBackCatalogRulesAndNewLinkFiles()
    {
        var root = Root(); var database = Path.Combine(root, "test.db"); var store = new SqliteLauncherStore(database); await store.InitializeAsync();
        using (var connection = new SqliteConnection("Data Source=" + database))
        {
            connection.Open(); using var command = connection.CreateCommand();
            command.CommandText = "CREATE TRIGGER fail_fixture BEFORE INSERT ON customizations WHEN NEW.item_id = 'a' BEGIN SELECT RAISE(ABORT, 'fixture'); END"; command.ExecuteNonQuery();
        }
        using var worker = new ShellStaWorker(); var service = new ZipLauncherBackup(worker, new NoIcons(), root, store);
        var executable = Path.Combine(root, "fixture.exe"); await File.WriteAllTextAsync(executable, "never executed");
        var snapshot = new LauncherBackupSnapshot(new([new("g", "组", "#73A6BB")], [new("a", "App", "g", "manual", new(LaunchTargetKind.Executable, executable))]), [new("a", Hidden: true)]);
        var file = Path.Combine(root, "backup.zip"); await service.ExportAsync(file, snapshot, default); var preview = await service.InspectAsync(file, default);
        await Assert.ThrowsAsync<SqliteException>(() => service.ImportAsync(preview, new(CatalogSnapshot.Empty, []), default));
        Assert.Empty((await store.LoadCatalogAsync()).Items); Assert.Empty(await store.LoadCustomizationsAsync()); Assert.Empty(Directory.GetFiles(Path.Combine(root, "shortcuts"), "*", SearchOption.AllDirectories));
        Assert.Equal("never executed", await File.ReadAllTextAsync(executable));
    }

    [Fact]
    public async Task MissingSourceExportKeepsReferenceAndProtocolAndDocumentLinksMigrate()
    {
        var root = Root(); var document = Path.Combine(root, "file.txt"); await File.WriteAllTextAsync(document, "content");
        using var worker = new ShellStaWorker(); var store = new SqliteLauncherStore(Path.Combine(root, "test.db")); await store.InitializeAsync(); var service = new ZipLauncherBackup(worker, new NoIcons(), root, store);
        var items = new LauncherItem[] { new("a", "Missing", "g", "manual", new(LaunchTargetKind.Shortcut, Path.Combine(root, "missing.lnk"))),
            new("b", "Document", "g", "manual", new(LaunchTargetKind.ShellItem, document)), new("c", "Web", "g", "manual", new(LaunchTargetKind.Uri, "https://example.com/")) };
        var file = Path.Combine(root, "backup.zip"); Assert.Single(await service.ExportAsync(file, new(new([new("g", "组", "#73A6BB")], items), []), default));
        var preview = await service.InspectAsync(file, default); Assert.Equal(2, preview.Manifest.Links.Count);
        var result = await service.ImportAsync(preview, new(CatalogSnapshot.Empty, []), default); Assert.Equal(3, result.Added);
        Assert.Equal(items[0].Target, result.Snapshot.Catalog.Items[0].Target); Assert.EndsWith(".url", result.Snapshot.Catalog.Items[2].Target.Value);
        Assert.Equal(document, await worker.RunAsync(() => WindowsShortcutInspector.Read(result.Snapshot.Catalog.Items[1].Target.Value).TargetPath));
    }

    [Fact]
    public async Task ClosedPreviewIgnoresLateReadAndEntryRelocationPreservesIdentityAndRules()
    {
        var snapshot = new LauncherBackupSnapshot(new([new("g", "组", "#73A6BB")], [new("a", "Word", "g", "manual", new(LaunchTargetKind.Executable, "old.exe"))]), [new("a", NetworkRule: new(NetworkConditionKind.ProxyOff))]);
        var model = new MainViewModel(snapshot.Catalog, new(), new HoneycombLayoutEngine(), new NoLaunch(), true, snapshot.Customizations);
        var service = new BackupFixture(); model.BackupService = service; model.Open(); model.OpenSettings();
        var pending = model.InspectBackupAsync("fixture.zip"); model.CloseSettings(); service.Wait.SetResult(new("fixture.zip", "digest", new(1, CatalogSnapshot.Empty, [], [], [])));
        Assert.False(await pending); Assert.False(model.HasBackupPreview);
        model.SearchInitial('w'); await model.OpenApplicationSettingsAsync(model.KeyboardTile!);
        model.ReplaceTargetAction = (id, path) => Task.FromResult(snapshot.Catalog with { Items = [snapshot.Catalog.Items[0] with { Target = new(LaunchTargetKind.Executable, path) }] });
        Assert.True(await model.ReplaceApplicationTargetAsync("new.exe")); model.SearchInitial('w'); Assert.Equal("a", model.KeyboardTileId);
        await model.ActivateKeyboardSelectionAsync(); Assert.True(model.IsLaunchPromptOpen); // Original network rule survives relocation.
    }

    private static string Root() { var root = Path.GetFullPath(Path.Combine(Environment.GetEnvironmentVariable("NEBULA_TEST_ROOT") ?? "work/test-data", "backup-" + Guid.NewGuid().ToString("N"))); Directory.CreateDirectory(root); return root; }
    private sealed class NoIcons : IApplicationIconProvider { public Task<byte[]?> GetIconAsync(LaunchTarget target, CancellationToken token) => Task.FromResult<byte[]?>(null); }
    private sealed class NoLaunch : IApplicationLauncher { public void Launch(LauncherItem item) => throw new InvalidOperationException("Never launch in backup checks."); }
    private sealed class BackupFixture : ILauncherBackup
    {
        public TaskCompletionSource<BackupPreview> Wait = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public Task<BackupPreview> InspectAsync(string path, CancellationToken token) => Wait.Task;
        public Task<IReadOnlyList<string>> ExportAsync(string path, LauncherBackupSnapshot snapshot, CancellationToken token) => Task.FromResult<IReadOnlyList<string>>([]);
        public Task<BackupImportResult> ImportAsync(BackupPreview preview, LauncherBackupSnapshot current, CancellationToken token) => throw new NotSupportedException();
    }
}

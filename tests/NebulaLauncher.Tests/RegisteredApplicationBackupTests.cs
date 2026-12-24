using System.IO.Compression;
using System.Text.Json;
using NebulaLauncher.Application.Catalog;
using NebulaLauncher.Application.Contracts;
using NebulaLauncher.Core.Models;
using NebulaLauncher.Infrastructure.Windows.Persistence;
using NebulaLauncher.Infrastructure.Windows.Shell;

namespace NebulaLauncher.Tests;

public sealed class RegisteredApplicationBackupTests
{
    [Fact]
    public async Task BackupMigratesApplicationIdentityAndRulesWithoutPackageFilesOrExplorerLinks()
    {
        var root = Path.Combine(Environment.GetEnvironmentVariable("NEBULA_TEST_ROOT") ?? Path.Combine(AppContext.BaseDirectory, "test-data"), Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        using var worker = new ShellStaWorker();
        var store = new SqliteLauncherStore(Path.Combine(root, "target", "launcher.db"));
        await store.InitializeAsync();
        var backup = new ZipLauncherBackup(worker, new NoIcons(), Path.Combine(root, "target"), store);
        var appId = "Example.Chat_abc123!App";
        var item = new LauncherItem(RegisteredApplicationIdentity.ItemId(appId), "Chat", "custom:one",
            RegisteredApplicationIdentity.SourceId, RegisteredApplicationIdentity.CreateTarget(appId));
        var row = new UserCustomization(item.Id, "我的聊天", "custom:one", Hidden: true,
            NetworkRule: new(NetworkConditionKind.ProxyOff), InputRule: new("fixture-profile", "English"))
        { AdditionalData = new() { ["future"] = JsonSerializer.SerializeToElement(7) }, LaunchOptions = new() { Arguments = "--fixture" } };
        var snapshot = new LauncherBackupSnapshot(new([new("custom:one", "自选", "#87CBB7")], [item]), [row]);
        var path = Path.Combine(root, "backup.zip");

        Assert.Empty(await backup.ExportAsync(path, snapshot, default));
        using (var zip = ZipFile.OpenRead(path)) Assert.Equal("manifest.json", Assert.Single(zip.Entries).FullName);
        var preview = await backup.InspectAsync(path, default);
        Assert.Empty(preview.Manifest.Links);
        var imported = await backup.ImportAsync(preview, new(CatalogSnapshot.Empty, []), default);
        var restored = Assert.Single(imported.Snapshot.Catalog.Items);
        Assert.Equal(item.Target, restored.Target);
        Assert.Equal(item.Id, restored.Id);
        Assert.Equal("manual", restored.SourceId);
        Assert.Empty(imported.Warnings);

        var migration = await ManagedImportMigration.ApplyAsync(imported.Snapshot.Catalog, new NoImport());
        Assert.Empty(migration.Warnings);
        Assert.Equal(restored, Assert.Single(migration.Catalog.Items));
        var restarted = new SqliteLauncherStore(Path.Combine(root, "target", "launcher.db"));
        var saved = Assert.Single(await restarted.LoadCustomizationsAsync());
        Assert.True(saved.Hidden);
        Assert.Equal(row.NetworkRule, saved.NetworkRule);
        Assert.Equal(row.InputRule, saved.InputRule);
        Assert.Equal("--fixture", saved.LaunchOptions!.Arguments);
        Assert.Equal(7, saved.AdditionalData!["future"].GetInt32());
    }

    private sealed class NoIcons : IApplicationIconProvider
    {
        public Task<byte[]?> GetIconAsync(LaunchTarget target, CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("Registered backups must use the manifest identity, not capture a package file.");
    }

    private sealed class NoImport : IShortcutImporter
    {
        public bool IsManaged(LaunchTarget target) => throw new InvalidOperationException("Registered entrances are not filesystem shortcuts.");
        public Task<ShortcutImportResult> ImportAsync(string path, CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("Do not try to import a Shell identity as a file.");
    }
}

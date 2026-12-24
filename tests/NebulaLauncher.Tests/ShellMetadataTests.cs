using System.Runtime.InteropServices;
using NebulaLauncher.Application.Catalog;
using NebulaLauncher.Core.Models;
using NebulaLauncher.Infrastructure.Windows.Discovery;
using NebulaLauncher.Infrastructure.Windows.Persistence;
using NebulaLauncher.Infrastructure.Windows.Shell;

namespace NebulaLauncher.Tests;

public sealed class ShellMetadataTests
{
    [Fact]
    public async Task RealShellLinksAreInspectedFilteredAndCachedWithoutLaunchingTargets()
    {
        var folder = CreateDirectory();
        var executable = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe");
        var document = Path.Combine(folder, "guide.pdf");
        await File.WriteAllTextAsync(document, "Metadata fixture; not a real PDF.");
        using var worker = new ShellStaWorker();
        await worker.RunAsync(() =>
        {
            CreateLink(Path.Combine(folder, "Application.lnk"), executable, "/select,example", executable);
            CreateLink(Path.Combine(folder, "Application second profile.lnk"), executable, "/select,other", executable);
            CreateLink(Path.Combine(folder, "Maintenance.lnk"), Path.Combine(Environment.SystemDirectory, "msiexec.exe"), "/x{A0000000-0000-0000-0000-000000000000}", "");
            CreateLink(Path.Combine(folder, "Reference.lnk"), document, "", "");
            return true;
        });
        await File.WriteAllTextAsync(Path.Combine(folder, "Website.url"), "[InternetShortcut]\nURL=https://example.com\n");
        await File.WriteAllTextAsync(Path.Combine(folder, "Game.url"), $"[InternetShortcut]\nURL=steam://rungameid/12345\nIconFile={executable}\nIconIndex=0\n");
        var metadata = await worker.RunAsync(() => WindowsShortcutInspector.Read(Path.Combine(folder, "Application.lnk")));
        Assert.Equal(executable, metadata.TargetPath, ignoreCase: true);
        Assert.Equal("/select,example", metadata.Arguments);
        var icons = new WindowsApplicationIconProvider(worker, Path.Combine(folder, "icons"));
        var scan = await new FolderApplicationDiscovery(worker, icons).DiscoverAsync([new("test", "Test", folder, "installed")]);
        Assert.Empty(scan.Warnings);
        Assert.Equal(3, scan.Items.Count);
        Assert.Equal(3, scan.Exclusions!.Count);
        Assert.Equal(3, scan.Items.Select(x => x.Id).Distinct().Count());
        Assert.Equal(FunctionalCategories.Games, scan.Items.Single(x => x.Name == "Game").CategoryId);
        Assert.All(scan.Items.Where(x => x.Name.StartsWith("Application", StringComparison.Ordinal)),
            item => Assert.Equal(FunctionalCategories.System, item.CategoryId));
        Assert.Equal(3, Directory.GetFiles(Path.Combine(folder, "icons"), "*.png").Length);
        var gameIcon = await icons.GetIconAsync(scan.Items.Single(x => x.Name == "Game").Target);
        Assert.NotNull(gameIcon);
        Assert.Equal(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 }, gameIcon[..8]);
    }

    [Fact]
    public async Task PersistentIconCacheSurvivesRestartAndRepairsCorruptFiles()
    {
        var folder = CreateDirectory();
        var executable = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe");
        using var worker = new ShellStaWorker();
        var target = new LaunchTarget(LaunchTargetKind.Executable, executable);
        var initial = await new WindowsApplicationIconProvider(worker, folder).GetIconAsync(target);
        Assert.NotNull(initial);
        Assert.Equal(64, System.Buffers.Binary.BinaryPrimitives.ReadInt32BigEndian(initial.AsSpan(16, 4)));
        Assert.Equal(64, System.Buffers.Binary.BinaryPrimitives.ReadInt32BigEndian(initial.AsSpan(20, 4)));
        var cachePath = Assert.Single(Directory.GetFiles(folder, "*.png"));
        var writeTime = File.GetLastWriteTimeUtc(cachePath);
        var restored = await new WindowsApplicationIconProvider(worker, folder).GetIconAsync(target);
        Assert.Equal(initial, restored);
        Assert.Equal(writeTime, File.GetLastWriteTimeUtc(cachePath));
        await File.WriteAllTextAsync(cachePath, "damaged cache");
        var repaired = await new WindowsApplicationIconProvider(worker, folder).GetIconAsync(target);
        Assert.Equal(initial, repaired);
        Assert.Equal(initial, await File.ReadAllBytesAsync(cachePath));
    }

    [Fact]
    public async Task FilteringOldCatalogKeepsManualAndCustomizedEntriesEvenWithOfflineSources()
    {
        var folder = CreateDirectory();
        var manualPath = Path.Combine(folder, "Uninstall manual.lnk");
        var customPath = Path.Combine(folder, "Uninstall customized.lnk");
        var obsoletePath = Path.Combine(folder, "Uninstall obsolete.lnk");
        foreach (var path in new[] { manualPath, customPath, obsoletePath }) await File.WriteAllTextAsync(path, "fixture");
        var manual = FolderApplicationDiscovery.FromFile(manualPath, "manual", "manual");
        var custom = FolderApplicationDiscovery.FromFile(customPath, "installed", "scan");
        var obsolete = FolderApplicationDiscovery.FromFile(obsoletePath, "installed", "scan");
        var offline = new LauncherItem("offline", "Offline app", "installed", "offline", new(LaunchTargetKind.Shortcut, "missing.lnk"));
        var database = Path.Combine(folder, "launcher.db");
        var store = new SqliteLauncherStore(database);
        await store.InitializeAsync();
        var customization = new UserCustomization(custom.Id, "我保留的维护程序", "manual", new(0.2, 0.4));
        await store.SaveCustomizationAsync(customization);
        var catalog = WindowsDefaults.CreateCatalog() with { Items = [manual, custom, obsolete, offline] };
        var settings = new LauncherSettings { Sources = [new("scan", "Local", folder, "installed"), new("offline", "Offline", Path.Combine(folder, "missing"), "installed")] };
        var result = await new LauncherCatalogService(store, new FolderApplicationDiscovery()).RefreshAsync(catalog, settings);
        Assert.NotEmpty(result.Warnings);
        Assert.Equal(3, result.Exclusions.Count);
        Assert.DoesNotContain(result.Catalog.Items, x => x.Id == obsolete.Id);
        Assert.Contains(result.Catalog.Items, x => x.Id == manual.Id && x.SourceId == "manual");
        Assert.Contains(result.Catalog.Items, x => x.Id == offline.Id);
        var restarted = new SqliteLauncherStore(database);
        await restarted.InitializeAsync();
        var customizations = await restarted.LoadCustomizationsAsync();
        Assert.Equal(customization, Assert.Single(customizations));
        var projected = CatalogProjector.Apply(await restarted.LoadCatalogAsync(), customizations);
        Assert.Contains(projected.Items, x => x.Id == custom.Id && x.Name == customization.DisplayName && x.CategoryId == "manual");
    }

    private static string CreateDirectory()
    {
        var root = Environment.GetEnvironmentVariable("NEBULA_TEST_ROOT") ?? Path.Combine(AppContext.BaseDirectory, "test-data");
        var folder = Path.Combine(root, Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        return folder;
    }

    private static void CreateLink(string path, string target, string arguments, string icon)
    {
        // WScript.Shell is used only to save fixture metadata. No Run/Exec or target invocation.
        var shell = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell", throwOnError: true)!)!;
        object? shortcut = null;
        try
        {
            shortcut = ((dynamic)shell).CreateShortcut(path);
            ((dynamic)shortcut).TargetPath = target;
            ((dynamic)shortcut).Arguments = arguments;
            if (icon.Length > 0) ((dynamic)shortcut).IconLocation = icon + ",0";
            ((dynamic)shortcut).Save();
        }
        finally
        {
            if (shortcut is not null) Marshal.FinalReleaseComObject(shortcut);
            Marshal.FinalReleaseComObject(shell);
        }
    }
}

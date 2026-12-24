using NebulaLauncher.Application.Catalog;
using NebulaLauncher.Core.Models;
using NebulaLauncher.Infrastructure.Windows.Persistence;
using NebulaLauncher.Infrastructure.Windows.Shell;

namespace NebulaLauncher.Tests;

public sealed class ManagedImportTests
{
    [Fact]
    public async Task LinkImportCreatesOwnedLinkToRealTargetWithArgumentsWorkingDirectoryAndIndependentIcon()
    {
        var root = CreateDirectory();
        var executable = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe");
        using var worker = new ShellStaWorker();
        var provider = new WindowsApplicationIconProvider(worker, Path.Combine(root, "cache"));
        var importer = new ManagedShortcutImporter(worker, provider, Path.Combine(root, "shortcuts"));
        var source = Path.Combine(root, "源快捷方式.lnk");
        await worker.RunAsync(() => { WindowsShortcutInspector.CreateLink(source, new(executable, "/select,example", executable, WorkingDirectory: root)); return true; });
        var before = await File.ReadAllBytesAsync(source);
        var result = await importer.ImportAsync(source);
        Assert.True(importer.IsManaged(result.Item.Target));
        Assert.True(result.IconCaptured);
        Assert.Equal(before, await File.ReadAllBytesAsync(source));
        Assert.NotEqual(source, result.Item.Target.Value);
        var metadata = await worker.RunAsync(() => WindowsShortcutInspector.Read(result.Item.Target.Value));
        Assert.Equal(executable, metadata.TargetPath, ignoreCase: true);
        Assert.Equal("/select,example", metadata.Arguments);
        Assert.Equal(root, metadata.WorkingDirectory, ignoreCase: true);
        Assert.True(File.Exists(metadata.IconPath));
        var ico = await File.ReadAllBytesAsync(metadata.IconPath);
        Assert.Equal(64, ico[6]); Assert.Equal(64, ico[7]);
        Assert.Equal((int)ico[6], System.Buffers.Binary.BinaryPrimitives.ReadInt32BigEndian(ico.AsSpan(22 + 16, 4)));
        Assert.Equal((int)ico[7], System.Buffers.Binary.BinaryPrimitives.ReadInt32BigEndian(ico.AsSpan(22 + 20, 4)));
        Assert.StartsWith(Path.Combine(root, "shortcuts", "icons"), metadata.IconPath, StringComparison.OrdinalIgnoreCase);
        var repeated = await importer.ImportAsync(source);
        Assert.Equal(result.Item.Id, repeated.Item.Id);
        Assert.Equal(result.Item.Target, repeated.Item.Target);
        Assert.Single(Directory.GetFiles(Path.Combine(root, "shortcuts"), "*.lnk"));
        File.Delete(source);
        var reloaded = await worker.RunAsync(() => WindowsShortcutInspector.Read(result.Item.Target.Value));
        Assert.Equal(executable, reloaded.TargetPath, ignoreCase: true);
        Assert.NotNull(await new WindowsApplicationIconProvider(worker, Path.Combine(root, "fresh-icons")).GetIconAsync(result.Item.Target));
    }

    [Fact]
    public async Task ProgramsDocumentsAndProtocolLinksAreWrappedWithoutMovingTargetsOrCollidingNames()
    {
        var root = CreateDirectory(); using var worker = new ShellStaWorker();
        var importer = new ManagedShortcutImporter(worker, new(worker, Path.Combine(root, "cache")), Path.Combine(root, "shortcuts"));
        var executable = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe");
        var program = await importer.ImportAsync(executable);
        Assert.EndsWith(".lnk", program.Item.Target.Value);
        foreach (var folder in new[] { "one", "two" })
        {
            Directory.CreateDirectory(Path.Combine(root, folder));
            var file = Path.Combine(root, folder, "笔记.txt"); await File.WriteAllTextAsync(file, folder);
            var imported = await importer.ImportAsync(file);
            var metadata = await worker.RunAsync(() => WindowsShortcutInspector.Read(imported.Item.Target.Value));
            Assert.Equal(file, metadata.TargetPath, ignoreCase: true);
            Assert.Equal(folder, await File.ReadAllTextAsync(file));
        }
        Assert.Equal(3, Directory.GetFiles(Path.Combine(root, "shortcuts"), "*.lnk").Length);
        var url = Path.Combine(root, "game.url");
        await File.WriteAllTextAsync(url, $"[InternetShortcut]\nURL=steam://rungameid/12345\nIconFile={executable}\n");
        var game = await importer.ImportAsync(url);
        Assert.EndsWith(".url", game.Item.Target.Value);
        Assert.Equal("steam://rungameid/12345", (await worker.RunAsync(() => WindowsShortcutInspector.Read(game.Item.Target.Value))).TargetPath);
    }

    [Fact]
    public async Task InvalidAndCyclicLinksFailWithoutCreatingManagedEntrypoints()
    {
        var root = CreateDirectory(); using var worker = new ShellStaWorker();
        var importer = new ManagedShortcutImporter(worker, new(worker, Path.Combine(root, "cache")), Path.Combine(root, "shortcuts"));
        var invalid = Path.Combine(root, "bad.lnk"); await File.WriteAllTextAsync(invalid, "invalid");
        await Assert.ThrowsAsync<InvalidDataException>(() => importer.ImportAsync(invalid));
        var cycle = Path.Combine(root, "cycle.url");
        await File.WriteAllTextAsync(cycle, "[InternetShortcut]\nURL=" + new Uri(cycle).AbsoluteUri + "\n");
        await Assert.ThrowsAsync<InvalidDataException>(() => importer.ImportAsync(cycle));
        Assert.False(Directory.Exists(Path.Combine(root, "shortcuts")));
        Assert.True(File.Exists(invalid)); Assert.True(File.Exists(cycle));
    }

    [Fact]
    public async Task OldManualReferencesMigrateWithoutChangingIdsOrCustomizationsAndMissingOnesStay()
    {
        var root = CreateDirectory(); using var worker = new ShellStaWorker();
        var importer = new ManagedShortcutImporter(worker, new(worker, Path.Combine(root, "cache")), Path.Combine(root, "shortcuts"));
        var executable = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe");
        var original = new LauncherItem("old-id", "我的名称", "cat", "manual", new(LaunchTargetKind.Executable, executable));
        var missing = original with { Id = "missing", Target = new(LaunchTargetKind.Shortcut, Path.Combine(root, "missing.lnk")) };
        var scanned = original with { Id = "scan", SourceId = "scan" };
        var catalog = new CatalogSnapshot([new("cat", "分类", "#FFFFFF")], [original, missing, scanned]);
        var migrated = await ManagedImportMigration.ApplyAsync(catalog, importer);
        Assert.Single(migrated.Warnings);
        Assert.Equal(original with { Target = migrated.Catalog.Items[0].Target }, migrated.Catalog.Items[0]);
        Assert.Equal(missing, migrated.Catalog.Items[1]); Assert.Equal(scanned, migrated.Catalog.Items[2]);
        var store = new SqliteLauncherStore(Path.Combine(root, "launcher.db")); await store.InitializeAsync();
        var custom = new UserCustomization("old-id", "人工名称", "cat", new(1, 2), true);
        await store.SaveCustomizationAsync(custom); await store.SaveCatalogAsync(migrated.Catalog);
        var again = await ManagedImportMigration.ApplyAsync(await store.LoadCatalogAsync(), importer);
        Assert.Equal(migrated.Catalog.Items, again.Catalog.Items);
        Assert.Equal(custom, Assert.Single(await store.LoadCustomizationsAsync()));
    }

    [Theory]
    [InlineData("data-root")]
    [InlineData("shortcuts")]
    [InlineData("icons")]
    public async Task ImportRejectsJunctionsWithoutWritingIntoTheirTarget(string location)
    {
        var root = CreateDirectory(); var dataRoot = Path.Combine(root, "data");
        var external = Path.Combine(root, "external"); Directory.CreateDirectory(external);
        var marker = Path.Combine(external, "keep.txt"); await File.WriteAllTextAsync(marker, "unchanged");
        var shortcuts = Path.Combine(dataRoot, "shortcuts");
        var junction = location switch { "data-root" => dataRoot, "shortcuts" => shortcuts, _ => Path.Combine(shortcuts, "icons") };
        Directory.CreateDirectory(Path.GetDirectoryName(junction)!);
        var source = Path.Combine(root, "source.txt"); await File.WriteAllTextAsync(source, "never executed");
        var process = new System.Diagnostics.ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "cmd.exe"))
        {
            Arguments = $"/d /c mklink /J \"{junction}\" \"{external}\"", CreateNoWindow = true, UseShellExecute = false,
            RedirectStandardOutput = true, RedirectStandardError = true
        };
        using (var creation = System.Diagnostics.Process.Start(process)!)
        { await creation.WaitForExitAsync(); Assert.Equal(0, creation.ExitCode); }
        try
        {
            Assert.True((File.GetAttributes(junction) & FileAttributes.ReparsePoint) != 0);
            using var worker = new ShellStaWorker();
            var importer = new ManagedShortcutImporter(worker, new(worker, Path.Combine(root, "cache")), shortcuts);
            await Assert.ThrowsAsync<InvalidDataException>(() => importer.ImportAsync(source));
            if (location != "icons") Assert.False(importer.IsManaged(new(LaunchTargetKind.Shortcut, Path.Combine(shortcuts, "owned.lnk"))));
            Assert.Equal(new[] { marker }, Directory.GetFiles(external, "*", SearchOption.AllDirectories));
            Assert.Equal("unchanged", await File.ReadAllTextAsync(marker)); Assert.Equal("never executed", await File.ReadAllTextAsync(source));
        }
        finally
        {
            // Remove only this verified link; never recursively delete its target.
            Assert.StartsWith(root + Path.DirectorySeparatorChar, Path.GetFullPath(junction));
            if ((File.GetAttributes(junction) & FileAttributes.ReparsePoint) != 0) Directory.Delete(junction);
        }
        Assert.True(File.Exists(marker));
    }

    [Fact]
    public void ManagedDetectionRequiresTheOwnedDirectoryRatherThanAPrefixOrRelativePath()
    {
        var root = CreateDirectory(); using var worker = new ShellStaWorker(); var shortcuts = Path.Combine(root, "shortcuts");
        var importer = new ManagedShortcutImporter(worker, new(worker, Path.Combine(root, "cache")), shortcuts);
        Assert.True(importer.IsManaged(new(LaunchTargetKind.Shortcut, Path.Combine(shortcuts, "owned.lnk"))));
        Assert.False(importer.IsManaged(new(LaunchTargetKind.Shortcut, Path.Combine(root, "shortcuts-other", "owned.lnk"))));
        Assert.False(importer.IsManaged(new(LaunchTargetKind.Shortcut, Path.Combine(shortcuts, "..", "outside.lnk"))));
        Assert.False(importer.IsManaged(new(LaunchTargetKind.Shortcut, "relative.lnk")));
        Assert.False(importer.IsManaged(new(LaunchTargetKind.Executable, Path.Combine(shortcuts, "owned.exe"))));
    }

    private static string CreateDirectory()
    {
        var root = Environment.GetEnvironmentVariable("NEBULA_TEST_ROOT") ?? Path.Combine("work", "test-data");
        var path = Path.GetFullPath(Path.Combine(root, Guid.NewGuid().ToString("N")));
        Directory.CreateDirectory(path); return path;
    }
}

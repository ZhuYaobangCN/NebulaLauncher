using System.IO.Compression;
using System.Text.Json;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Data.Sqlite;
using NebulaLauncher.App.ViewModels;
using NebulaLauncher.Application.Contracts;
using NebulaLauncher.Core.Layout;
using NebulaLauncher.Core.Models;
using NebulaLauncher.Infrastructure.Windows.Persistence;
using NebulaLauncher.Infrastructure.Windows.Shell;

namespace NebulaLauncher.Tests;

public sealed class CustomIconTests
{
    [Theory]
    [InlineData(".png")]
    [InlineData(".jpg")]
    [InlineData(".jpeg")]
    [InlineData(".ico")]
    public async Task CaptureCreatesIndependentRelativeResourceAndKeepsSource(string extension)
    {
        var root = Root(); var source = Path.Combine(root, "source" + extension);
        var bytes = ImageBytes(extension); await File.WriteAllBytesAsync(source, bytes);
        var store = new WindowsCustomIconStore(root); var path = await store.CaptureAsync(source);
        Assert.StartsWith("shortcuts/icons/custom/", path); Assert.False(Path.IsPathRooted(path));
        Assert.Equal(bytes, await File.ReadAllBytesAsync(source)); File.Delete(source);
        var captured = Assert.IsType<byte[]>(await store.ReadAsync(path));
        using var stream = new MemoryStream(captured); var decoder = BitmapDecoder.Create(stream, BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
        Assert.Equal(2, decoder.Frames[0].PixelWidth); Assert.Equal(3, decoder.Frames[0].PixelHeight);
        await store.DeleteAsync(path); Assert.Null(await store.ReadAsync(path));
    }

    [Theory]
    [InlineData("../outside.png")]
    [InlineData("shortcuts/icons/custom/../../outside.png")]
    [InlineData("C:/outside.png")]
    [InlineData("shortcuts/icons/custom/image.exe")]
    [InlineData("shortcuts/icons/custom/image.png\n")]
    public async Task ReadingAndCleanupCannotEscapeOwnedDirectory(string path)
    {
        var root = Root(); var source = Path.Combine(root, "outside.png"); await File.WriteAllBytesAsync(source, ImageBytes());
        var store = new WindowsCustomIconStore(root); Assert.Null(await store.ReadAsync(path));
        await Assert.ThrowsAsync<InvalidDataException>(() => store.DeleteAsync(path)); Assert.True(File.Exists(source));
    }

    [Fact]
    public async Task CaptureRejectsUnsupportedDamagedAndOversizedInputWithoutCreatingResource()
    {
        var root = Root(); var store = new WindowsCustomIconStore(root);
        var source = Path.Combine(root, "fixture.exe"); await File.WriteAllTextAsync(source, "never executed");
        await Assert.ThrowsAsync<InvalidDataException>(() => store.CaptureAsync(source));
        source = Path.Combine(root, "damaged.png"); await File.WriteAllTextAsync(source, "not an image");
        await Assert.ThrowsAnyAsync<Exception>(() => store.CaptureAsync(source));
        source = Path.Combine(root, "large.png"); using (var output = File.Create(source)) output.SetLength(8L * 1024 * 1024 + 1);
        await Assert.ThrowsAsync<InvalidDataException>(() => store.CaptureAsync(source));
        Assert.False(Directory.Exists(Path.Combine(root, "shortcuts")));
    }

    [Fact]
    public async Task CapturePreservesAspectRatioAndCapsLargeImagesAt256Pixels()
    {
        var root = Root(); var source = Path.Combine(root, "large-image.png");
        var bitmap = BitmapSource.Create(512, 1024, 96, 96, PixelFormats.Bgra32, null, new byte[512 * 1024 * 4], 512 * 4);
        var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using (var output = File.Create(source)) encoder.Save(output);
        var store = new WindowsCustomIconStore(root); var captured = await store.CaptureAsync(source);
        using var stream = new MemoryStream((await store.ReadAsync(captured))!);
        var frame = BitmapDecoder.Create(stream, BitmapCreateOptions.None, BitmapCacheOption.OnLoad).Frames[0];
        Assert.Equal(128, frame.PixelWidth); Assert.Equal(256, frame.PixelHeight);
    }

    [Fact]
    public async Task CaptureRejectsUnsupportedImageFormatEvenWithSupportedExtension()
    {
        var root = Root(); var source = Path.Combine(root, "disguised.png");
        var bitmap = BitmapSource.Create(1, 1, 96, 96, PixelFormats.Bgra32, null, new byte[4], 4);
        var encoder = new BmpBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using (var output = File.Create(source)) encoder.Save(output);
        await Assert.ThrowsAsync<InvalidDataException>(() => new WindowsCustomIconStore(root).CaptureAsync(source));
        Assert.False(Directory.Exists(Path.Combine(root, "shortcuts")));
    }

    [Fact]
    public async Task SaveAndRestoreKeepAllOtherOverridesAndSchemaOneUnknownFields()
    {
        var root = Root(); var store = new SqliteLauncherStore(Path.Combine(root, "test.db")); await store.InitializeAsync();
        var original = JsonSerializer.Deserialize<UserCustomization>("""{"ItemId":"a","DisplayName":"自定名称","CategoryId":"g","Hidden":false,"NetworkRule":{"Kind":1,"FutureNetwork":42},"InputRule":{"ProfileId":"english","DisplayName":"English"},"LaunchOptions":{"Arguments":"--fixture"},"FutureItem":{"Keep":true}}""")!;
        var icons = new IconFixture(); var model = Model([original]); model.IconStore = icons;
        model.SaveLayoutAsync = changes => store.SaveCustomizationsAsync(changes); model.Open(); model.Expand("g");
        await model.OpenApplicationSettingsAsync(model.Tiles.First(t => t.Id == "a"));
        Assert.True(await model.CaptureApplicationIconAsync("fixture.png")); Assert.True(model.HasCustomApplicationIcon);
        var saved = Assert.Single(await store.LoadCustomizationsAsync()); Assert.Equal(icons.CapturedPath, saved.CustomIconPath);
        Assert.Equal(original.DisplayName, saved.DisplayName); Assert.Equal(original.CategoryId, saved.CategoryId);
        Assert.Equal(original.NetworkRule!.Kind, saved.NetworkRule!.Kind); Assert.Equal(42, saved.NetworkRule.AdditionalData!["FutureNetwork"].GetInt32());
        Assert.Equal(original.InputRule, saved.InputRule); Assert.Equal("--fixture", saved.LaunchOptions!.Arguments); Assert.True(saved.AdditionalData!["FutureItem"].GetProperty("Keep").GetBoolean());
        Assert.True(await model.RestoreApplicationIconAsync()); saved = Assert.Single(await store.LoadCustomizationsAsync()); Assert.Null(saved.CustomIconPath);
        Assert.Equal(original.NetworkRule.Kind, saved.NetworkRule!.Kind); Assert.Equal(42, saved.NetworkRule.AdditionalData!["FutureNetwork"].GetInt32()); Assert.Empty(icons.Deleted);
        using var connection = new SqliteConnection("Data Source=" + Path.Combine(root, "test.db")); connection.Open(); using var command = connection.CreateCommand();
        command.CommandText = "PRAGMA user_version"; Assert.Equal(1L, command.ExecuteScalar());
    }

    [Fact]
    public async Task FailedSaveRetainsOldIconAndEditorAndCleansOnlyNewCapture()
    {
        var icons = new IconFixture(); var model = Model([new("a") { CustomIconPath = "old.png" }]); model.IconStore = icons;
        model.SaveLayoutAsync = _ => throw new IOException("fixture failure"); model.Open(); model.Expand("g"); await model.OpenApplicationSettingsAsync(model.Tiles.First(t => t.Id == "a"));
        Assert.False(await model.CaptureApplicationIconAsync("new.png")); Assert.Equal("old.png", model.GetCustomIconPath("a"));
        Assert.True(model.IsApplicationSettingsOpen); Assert.Equal(icons.CapturedPath, Assert.Single(icons.Deleted)); Assert.False(model.IsSavingLayout);
    }

    [Fact]
    public async Task ClosedOrReplacedEditorRejectsLateCaptureWithoutSaving()
    {
        var icons = new IconFixture { CaptureWait = new(TaskCreationOptions.RunContinuationsAsynchronously) }; var model = Model(); model.IconStore = icons;
        var saves = 0; model.SaveLayoutAsync = _ => { saves++; return Task.CompletedTask; }; model.Open(); model.Expand("g");
        await model.OpenApplicationSettingsAsync(model.Tiles.First(t => t.Id == "a")); var pending = model.CaptureApplicationIconAsync("fixture.png");
        Assert.False(await model.CaptureApplicationIconAsync("second.png")); model.CloseApplicationSettings(force: true);
        icons.CaptureWait.SetResult(icons.CapturedPath); Assert.False(await pending); Assert.Equal(0, saves); Assert.Null(model.GetCustomIconPath("a")); Assert.Single(icons.Deleted);
    }

    [Fact]
    public async Task LateSavedIconDoesNotReplaceNewEditorPreviewOrReopenHiddenScene()
    {
        var icons = new IconFixture(); var model = Model(); model.IconStore = icons; var wait = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        model.SaveLayoutAsync = _ => wait.Task; model.Open(); model.Expand("g"); await model.OpenApplicationSettingsAsync(model.Tiles.First(t => t.Id == "a"));
        var pending = model.CaptureApplicationIconAsync("fixture.png"); model.Hide(); wait.SetResult(); Assert.True(await pending);
        Assert.False(model.IsApplicationSettingsOpen); Assert.Equal(NebulaLauncher.Core.Interaction.LauncherStage.Hidden, model.Session.Stage); Assert.Null(model.ApplicationIconPreviewBytes);
        Assert.Equal(icons.CapturedPath, model.GetCustomIconPath("a")); Assert.Empty(icons.Deleted);
        model.Open(); model.Expand("g"); await model.OpenApplicationSettingsAsync(model.Tiles.First(t => t.Id == "b")); await model.RefreshApplicationIconEditorAsync();
        Assert.False(model.HasCustomApplicationIcon); Assert.Null(model.ApplicationIconPreviewBytes);
    }

    [Fact]
    public async Task CustomIconSurvivesLayoutUndoAndCatalogRefresh()
    {
        var model = Model(); model.IconStore = new IconFixture(); model.Open(); model.Expand("g"); model.ToggleEditing();
        Assert.True(await model.RemoveTileAsync(model.Tiles.First(t => t.Id == "b"))); model.ToggleEditing();
        await model.OpenApplicationSettingsAsync(model.Tiles.First(t => t.Id == "a")); Assert.True(await model.CaptureApplicationIconAsync("fixture.png")); model.CloseApplicationSettings();
        Assert.True(await model.UndoLayoutAsync()); Assert.NotNull(model.GetCustomIconPath("a")); model.SetCatalog(Catalog()); Assert.NotNull(model.GetCustomIconPath("a")); model.Expand("g");
        Assert.Contains(model.Tiles, t => t.Id == "b");
    }

    [Fact]
    public async Task BackupMigratesHiddenCustomIconRelativelyAndKeepsExistingIdentity()
    {
        var root = Root(); var source = Path.Combine(root, "image.png"); await File.WriteAllBytesAsync(source, ImageBytes());
        var iconStore = new WindowsCustomIconStore(root); var icon = await iconStore.CaptureAsync(source);
        var row = new UserCustomization("a", Hidden: true) { CustomIconPath = icon, AdditionalData = new() { ["FutureIcon"] = JsonSerializer.SerializeToElement(12) } };
        using var worker = new ShellStaWorker(); var originalStore = new SqliteLauncherStore(Path.Combine(root, "original.db")); await originalStore.InitializeAsync();
        var export = new ZipLauncherBackup(worker, new NoIcons(), root, originalStore); var file = Path.Combine(root, "backup.zip");
        Assert.Empty(await export.ExportAsync(file, new(Catalog(), [row]), default));
        var destination = Path.Combine(root, "migrated"); var db = new SqliteLauncherStore(Path.Combine(destination, "test.db")); await db.InitializeAsync();
        var service = new ZipLauncherBackup(worker, new NoIcons(), destination, db); var preview = await service.InspectAsync(file, default);
        Assert.Single(preview.Manifest.CustomIcons!); await iconStore.DeleteAsync(icon); File.Delete(source);
        var result = await service.ImportAsync(preview, new(CatalogSnapshot.Empty, []), default); var migrated = result.Snapshot.Customizations.Single(c => c.ItemId == "a");
        Assert.True(migrated.Hidden); Assert.Equal(12, migrated.AdditionalData!["FutureIcon"].GetInt32());
        Assert.NotNull(await new WindowsCustomIconStore(destination).ReadAsync(migrated.CustomIconPath!)); Assert.False(Path.IsPathRooted(migrated.CustomIconPath!));
        var existing = new UserCustomization("a") { CustomIconPath = "local.png" };
        var preserved = await service.ImportAsync(preview, new(Catalog(), [existing]), default); Assert.Equal("local.png", preserved.Snapshot.Customizations.Single(c => c.ItemId == "a").CustomIconPath);
    }

    [Fact]
    public async Task BackupSnapshotFailureCleansNewCustomIconButNotExistingResources()
    {
        var root = Root(); var source = Path.Combine(root, "image.png"); await File.WriteAllBytesAsync(source, ImageBytes());
        var iconStore = new WindowsCustomIconStore(root); var icon = await iconStore.CaptureAsync(source);
        using var worker = new ShellStaWorker(); var db = new SqliteLauncherStore(Path.Combine(root, "test.db")); await db.InitializeAsync();
        var service = new ZipLauncherBackup(worker, new NoIcons(), root, db); var file = Path.Combine(root, "backup.zip");
        await service.ExportAsync(file, new(Catalog(), [new("a") { CustomIconPath = icon }]), default); var preview = await service.InspectAsync(file, default);
        using (var connection = new SqliteConnection("Data Source=" + Path.Combine(root, "test.db")))
        { connection.Open(); using var command = connection.CreateCommand(); command.CommandText = "CREATE TRIGGER fail_fixture BEFORE INSERT ON customizations BEGIN SELECT RAISE(ABORT, 'fixture'); END"; command.ExecuteNonQuery(); }
        await Assert.ThrowsAsync<SqliteException>(() => service.ImportAsync(preview, new(CatalogSnapshot.Empty, []), default));
        Assert.NotNull(await iconStore.ReadAsync(icon)); Assert.Single(Directory.GetFiles(Path.Combine(root, "shortcuts", "icons", "custom"))); Assert.Empty((await db.LoadCatalogAsync()).Items);
    }

    [Fact]
    public async Task ArchiveRejectsMismatchedOrInvalidCustomImageBeforeWriting()
    {
        var root = Root(); var file = Path.Combine(root, "bad.zip"); var entry = "custom-icons/" + new string('A', 64) + ".png";
        using (var zip = ZipFile.Open(file, ZipArchiveMode.Create))
        {
            using (var stream = zip.CreateEntry(entry).Open()) stream.Write("invalid image"u8);
            using var output = zip.CreateEntry("manifest.json").Open();
            JsonSerializer.Serialize(output, new BackupManifest(1, Catalog(), [new("a") { CustomIconPath = entry }], [], []) { CustomIcons = [new("a", entry)] });
        }
        using var worker = new ShellStaWorker(); var db = new SqliteLauncherStore(Path.Combine(root, "test.db")); await db.InitializeAsync();
        var service = new ZipLauncherBackup(worker, new NoIcons(), root, db); await Assert.ThrowsAnyAsync<Exception>(() => service.InspectAsync(file, default));
        Assert.False(Directory.Exists(Path.Combine(root, "shortcuts"))); Assert.Empty((await db.LoadCatalogAsync()).Items);
    }

    [Theory]
    [InlineData("mismatch")]
    [InlineData("duplicate")]
    [InlineData("newline")]
    public async Task ArchiveRejectsCustomIconIdentityMismatchDuplicatesAndTrailingNewlines(string fault)
    {
        var root = Root(); var file = Path.Combine(root, "bad-map.zip");
        var entry = "custom-icons/" + new string('A', 64) + ".png" + (fault == "newline" ? "\n" : "");
        var row = new UserCustomization("a") { CustomIconPath = fault == "mismatch" ? "different-resource.png" : entry };
        var customIcons = fault == "duplicate" ? new BackupCustomIcon[] { new("a", entry), new("a", entry) } : [new("a", entry)];
        using (var zip = ZipFile.Open(file, ZipArchiveMode.Create))
        {
            using (var stream = zip.CreateEntry(entry).Open()) stream.Write(ImageBytes());
            using var output = zip.CreateEntry("manifest.json").Open();
            JsonSerializer.Serialize(output, new BackupManifest(1, Catalog(), [row], [], []) { CustomIcons = customIcons });
        }
        using var worker = new ShellStaWorker(); var db = new SqliteLauncherStore(Path.Combine(root, "test.db")); await db.InitializeAsync();
        var service = new ZipLauncherBackup(worker, new NoIcons(), root, db);
        await Assert.ThrowsAsync<InvalidDataException>(() => service.InspectAsync(file, default));
        Assert.False(Directory.Exists(Path.Combine(root, "shortcuts")));
    }

    private static CatalogSnapshot Catalog() => new([new("g", "应用", "#73A6BB")], [new("a", "Alpha", "g", "fixture", new(LaunchTargetKind.Executable, @"C:\Fixture\a.exe")), new("b", "Beta", "g", "fixture", new(LaunchTargetKind.Executable, @"C:\Fixture\b.exe"))]);
    private static MainViewModel Model(IReadOnlyList<UserCustomization>? rows = null) => new(Catalog(), new(), new HoneycombLayoutEngine(), new NoLaunch(), true, rows);
    private static string Root() { var root = Path.GetFullPath(Path.Combine(Environment.GetEnvironmentVariable("NEBULA_TEST_ROOT") ?? "work/test-data", "custom-icons-" + Guid.NewGuid().ToString("N"))); Directory.CreateDirectory(root); return root; }
    private static byte[] ImageBytes(string extension = ".png")
    {
        var bitmap = BitmapSource.Create(2, 3, 96, 96, PixelFormats.Bgra32, null, Enumerable.Repeat((byte)220, 24).ToArray(), 8);
        BitmapEncoder encoder = extension is ".jpg" or ".jpeg" ? new JpegBitmapEncoder() : new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var output = new MemoryStream(); encoder.Save(output); var image = output.ToArray(); if (extension != ".ico") return image;
        using var ico = new MemoryStream(); using var writer = new BinaryWriter(ico); writer.Write((ushort)0); writer.Write((ushort)1); writer.Write((ushort)1);
        writer.Write((byte)2); writer.Write((byte)3); writer.Write((ushort)0); writer.Write((ushort)1); writer.Write((ushort)32); writer.Write(image.Length); writer.Write(22); writer.Write(image); return ico.ToArray();
    }
    private sealed class IconFixture : IApplicationIconStore
    {
        public string CapturedPath = "shortcuts/icons/custom/fixture.png"; public List<string> Deleted = []; public TaskCompletionSource<string>? CaptureWait;
        public Task<string> CaptureAsync(string source, CancellationToken token = default) => CaptureWait?.Task ?? Task.FromResult(CapturedPath);
        public Task<byte[]?> ReadAsync(string path, CancellationToken token = default) => Task.FromResult<byte[]?>([1, 2, 3]);
        public Task DeleteAsync(string path, CancellationToken token = default) { Deleted.Add(path); return Task.CompletedTask; }
    }
    private sealed class NoLaunch : IApplicationLauncher { public void Launch(LauncherItem item) => throw new InvalidOperationException("Never launch icon fixtures."); }
    private sealed class NoIcons : IApplicationIconProvider { public Task<byte[]?> GetIconAsync(LaunchTarget target, CancellationToken token = default) => Task.FromResult<byte[]?>(null); }
}

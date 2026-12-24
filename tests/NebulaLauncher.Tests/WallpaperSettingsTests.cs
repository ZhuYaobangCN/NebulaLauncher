using System.Text.Json;
using Microsoft.Data.Sqlite;
using NebulaLauncher.App.ViewModels;
using NebulaLauncher.Application.Contracts;
using NebulaLauncher.Core.Interaction;
using NebulaLauncher.Core.Layout;
using NebulaLauncher.Core.Models;
using NebulaLauncher.Infrastructure.Windows.Persistence;

namespace NebulaLauncher.Tests;

public sealed class WallpaperSettingsTests
{
    private const string OldPath = "wallpapers/old.png";
    private const string NewPath = "wallpapers/new.png";
    private static readonly byte[] OldBytes = [1, 2, 3];
    private static readonly byte[] NewBytes = [4, 5, 6];

    [Fact]
    public async Task StartupWithoutCustomWallpaperDoesNotReadOrSaveAnything()
    {
        var files = new WallpaperFixture(); var model = Model(files: files);
        model.SaveWallpaperAsync = _ => throw new InvalidOperationException("Startup must not save settings.");
        await model.InitializeWallpaperAsync();
        Assert.Null(model.Settings.CustomWallpaperPath); Assert.Null(model.WallpaperBytes); Assert.False(model.HasCustomWallpaper);
        Assert.Empty(files.Reads); Assert.Empty(files.Captures); Assert.Empty(files.Deleted);
    }

    [Fact]
    public async Task StartupReadsOwnedResourceWithoutOpeningSettingsOrSaving()
    {
        var files = new WallpaperFixture(); var model = Model(OldPath, files);
        model.SaveWallpaperAsync = _ => throw new InvalidOperationException("Startup must not save settings.");
        await model.InitializeWallpaperAsync();
        Assert.Equal(OldBytes, model.WallpaperBytes); Assert.True(model.HasCustomWallpaper); Assert.False(model.IsSettingsOpen);
        Assert.Equal(OldPath, Assert.Single(files.Reads)); Assert.Empty(files.Deleted);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task MissingOrDamagedStartupResourceFallsBackWithoutDiscardingReference(bool failRead)
    {
        var files = new WallpaperFixture
        {
            ReadHandler = _ => failRead ? Task.FromException<byte[]?>(new InvalidDataException("Fixture damaged image.")) : Task.FromResult<byte[]?>(null)
        };
        var model = Model(OldPath, files);
        model.SaveWallpaperAsync = _ => throw new InvalidOperationException("Missing resources must not rewrite settings.");
        await model.InitializeWallpaperAsync();
        Assert.Null(model.WallpaperBytes); Assert.Equal(OldPath, model.Settings.CustomWallpaperPath); Assert.True(model.HasCustomWallpaper);
        Assert.NotEmpty(model.WallpaperStatus); Assert.Empty(files.Deleted);
    }

    [Fact]
    public async Task CapturePersistsBeforeReplacingVisibleWallpaperAndPreservesOtherSettings()
    {
        var files = new WallpaperFixture(); var model = Model(OldPath, files); await model.InitializeWallpaperAsync(); OpenSettings(model);
        var save = Completion(); string? savedPath = null;
        model.SaveWallpaperAsync = path => { savedPath = path; return save.Task; };
        var pending = model.CaptureWallpaperAsync("chosen.jpg");
        Assert.Equal(NewPath, savedPath); Assert.Equal(OldPath, model.Settings.CustomWallpaperPath); Assert.Equal(OldBytes, model.WallpaperBytes);
        Assert.True(model.IsSavingLayout); Assert.False(model.CanChangeWallpaper); Assert.False(model.CanRestoreWallpaper);
        save.SetResult(); Assert.True(await pending);
        Assert.Equal(NewPath, model.Settings.CustomWallpaperPath); Assert.Equal(NewBytes, model.WallpaperBytes);
        Assert.Equal(37, model.Settings.TransparencyPercent); Assert.False(model.Settings.ScreenFlipEnabled);
        Assert.Equal("chosen.jpg", Assert.Single(files.Captures)); Assert.Equal(NewPath, files.Reads.Last()); Assert.Empty(files.Deleted);
        Assert.False(model.IsSavingLayout); Assert.True(model.CanChangeWallpaper); Assert.True(model.CanRestoreWallpaper);
    }

    [Fact]
    public async Task CaptureRequiresVisibleSettingsAndAnAvailableStore()
    {
        var files = new WallpaperFixture(); var model = Model(files: files);
        Assert.False(await model.CaptureWallpaperAsync("chosen.png")); model.Open(); Assert.False(await model.CaptureWallpaperAsync("chosen.png"));
        Assert.True(model.OpenSettings()); model.WallpaperStore = null; Assert.False(await model.CaptureWallpaperAsync("chosen.png"));
        model.WallpaperStore = files; model.Hide(); Assert.False(await model.CaptureWallpaperAsync("chosen.png"));
        Assert.Empty(files.Captures); Assert.Null(model.WallpaperBytes);
    }

    [Theory]
    [InlineData("capture")]
    [InlineData("read")]
    [InlineData("missing")]
    [InlineData("save")]
    public async Task FailureKeepsOldWallpaperAndDeletesOnlyThisOperationsNewFile(string stage)
    {
        var files = new WallpaperFixture(); var model = Model(OldPath, files); await model.InitializeWallpaperAsync(); OpenSettings(model);
        var saves = 0;
        if (stage == "capture") files.CaptureHandler = _ => Task.FromException<string>(new IOException("Capture failed."));
        if (stage == "read") files.ReadHandler = _ => Task.FromException<byte[]?>(new InvalidDataException("Image damaged."));
        if (stage == "missing") files.ReadHandler = _ => Task.FromResult<byte[]?>(null);
        model.SaveWallpaperAsync = _ => { saves++; return stage == "save" ? Task.FromException(new IOException("Save failed.")) : Task.CompletedTask; };
        Assert.False(await model.CaptureWallpaperAsync("chosen.png"));
        Assert.Equal(OldPath, model.Settings.CustomWallpaperPath); Assert.Equal(OldBytes, model.WallpaperBytes); Assert.True(model.IsSettingsOpen);
        Assert.False(model.IsSavingLayout); Assert.Equal(stage == "save" ? 1 : 0, saves);
        Assert.Equal(stage == "capture" ? [] : new[] { NewPath }, files.Deleted); Assert.DoesNotContain(OldPath, files.Deleted);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ClosedOrHiddenEditorCancelsLateCaptureBeforeReadOrSave(bool hide)
    {
        var capture = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        var files = new WallpaperFixture { CaptureHandler = _ => capture.Task }; var model = Model(OldPath, files);
        await model.InitializeWallpaperAsync(); OpenSettings(model); var saves = 0;
        model.SaveWallpaperAsync = _ => { saves++; return Task.CompletedTask; };
        var pending = model.CaptureWallpaperAsync("chosen.png");
        if (hide) model.Hide(); else model.CloseSettings();
        capture.SetResult(NewPath); Assert.False(await pending);
        Assert.Equal(0, saves); Assert.Equal(OldPath, Assert.Single(files.Reads)); Assert.Equal(NewPath, Assert.Single(files.Deleted));
        Assert.Equal(OldPath, model.Settings.CustomWallpaperPath); Assert.Equal(OldBytes, model.WallpaperBytes); Assert.False(model.IsSavingLayout);
        if (hide) Assert.Equal(LauncherStage.Hidden, model.Session.Stage);
    }

    [Fact]
    public async Task ClosedEditorCancelsLateDecodedImageAndDoesNotReviveAfterReopening()
    {
        var read = new TaskCompletionSource<byte[]?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var files = new WallpaperFixture(); var model = Model(OldPath, files); await model.InitializeWallpaperAsync(); OpenSettings(model);
        var saves = 0; model.SaveWallpaperAsync = _ => { saves++; return Task.CompletedTask; }; files.ReadHandler = _ => read.Task;
        var pending = model.CaptureWallpaperAsync("chosen.png"); model.CloseSettings();
        read.SetResult(NewBytes); Assert.False(await pending); Assert.True(model.OpenSettings());
        Assert.Equal(0, saves); Assert.Equal(NewPath, Assert.Single(files.Deleted)); Assert.Equal(OldBytes, model.WallpaperBytes);
        Assert.Equal(OldPath, model.Settings.CustomWallpaperPath); Assert.True(model.IsSettingsOpen);
    }

    [Fact]
    public async Task BusyCaptureRejectsSecondCaptureRestoreAndOtherLayoutSave()
    {
        var capture = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        var files = new WallpaperFixture { CaptureHandler = _ => capture.Task }; var model = Model(OldPath, files); OpenSettings(model);
        model.SaveWallpaperAsync = _ => Task.CompletedTask;
        var pending = model.CaptureWallpaperAsync("first.png");
        Assert.False(await model.CaptureWallpaperAsync("second.png")); Assert.False(await model.RestoreWallpaperAsync());
        Assert.False(await model.AddCategoryAsync("Blocked while saving")); Assert.Single(files.Captures);
        capture.SetResult(NewPath); Assert.True(await pending); Assert.False(model.IsSavingLayout);
    }

    [Fact]
    public async Task SaveAlreadyInProgressUpdatesGlobalStateAfterHideWithoutReopeningOrChangingEditorMessage()
    {
        var files = new WallpaperFixture(); var model = Model(OldPath, files); await model.InitializeWallpaperAsync(); OpenSettings(model);
        var save = Completion(); model.SaveWallpaperAsync = _ => save.Task; var beforeStatus = model.WallpaperStatus;
        var pending = model.CaptureWallpaperAsync("chosen.png"); model.Hide(); save.SetResult(); Assert.True(await pending);
        Assert.Equal(NewPath, model.Settings.CustomWallpaperPath); Assert.Equal(NewBytes, model.WallpaperBytes); Assert.Equal(beforeStatus, model.WallpaperStatus);
        Assert.Equal(LauncherStage.Hidden, model.Session.Stage); Assert.False(model.IsSettingsOpen); Assert.Empty(files.Deleted);
        model.Open(); Assert.True(model.OpenSettings()); Assert.True(model.HasCustomWallpaper);
    }

    [Fact]
    public async Task CleanupFailureDoesNotReplaceOriginalWallpaperOrLeaveSavingStateStuck()
    {
        var files = new WallpaperFixture { DeleteHandler = _ => Task.FromException(new IOException("Cleanup failed.")) };
        var model = Model(OldPath, files); await model.InitializeWallpaperAsync(); OpenSettings(model);
        model.SaveWallpaperAsync = _ => Task.FromException(new IOException("Save failed."));
        Assert.False(await model.CaptureWallpaperAsync("chosen.png"));
        Assert.Equal(OldPath, model.Settings.CustomWallpaperPath); Assert.Equal(OldBytes, model.WallpaperBytes); Assert.False(model.IsSavingLayout);
        Assert.Equal(NewPath, Assert.Single(files.Deleted)); Assert.True(model.CanChangeWallpaper);
    }

    [Fact]
    public async Task RestoreSavesNullAndKeepsOldOwnedFileAvailable()
    {
        var files = new WallpaperFixture(); var model = Model(OldPath, files); await model.InitializeWallpaperAsync(); OpenSettings(model);
        var saved = new List<string?>(); model.SaveWallpaperAsync = path => { saved.Add(path); return Task.CompletedTask; };
        Assert.True(await model.RestoreWallpaperAsync()); Assert.Null(Assert.Single(saved)); Assert.Null(model.Settings.CustomWallpaperPath);
        Assert.Null(model.WallpaperBytes); Assert.False(model.HasCustomWallpaper); Assert.False(model.CanRestoreWallpaper);
        Assert.Empty(files.Captures); Assert.Empty(files.Deleted); Assert.False(await model.RestoreWallpaperAsync()); Assert.Single(saved);
    }

    [Fact]
    public async Task FailedRestoreKeepsOldReferenceAndBytes()
    {
        var files = new WallpaperFixture(); var model = Model(OldPath, files); await model.InitializeWallpaperAsync(); OpenSettings(model);
        model.SaveWallpaperAsync = _ => Task.FromException(new IOException("Restore save failed."));
        Assert.False(await model.RestoreWallpaperAsync()); Assert.Equal(OldPath, model.Settings.CustomWallpaperPath); Assert.Equal(OldBytes, model.WallpaperBytes);
        Assert.True(model.CanRestoreWallpaper); Assert.Empty(files.Deleted); Assert.False(model.IsSavingLayout);
    }

    [Fact]
    public async Task LateStartupReadCannotReplaceNewlySavedWallpaper()
    {
        var read = new TaskCompletionSource<byte[]?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var files = new WallpaperFixture { ReadHandler = path => path == OldPath ? read.Task : Task.FromResult<byte[]?>(NewBytes) };
        var model = Model(OldPath, files); var startup = model.InitializeWallpaperAsync(); OpenSettings(model);
        model.SaveWallpaperAsync = _ => Task.CompletedTask; Assert.True(await model.CaptureWallpaperAsync("chosen.png"));
        read.SetResult(OldBytes); await startup;
        Assert.Equal(NewPath, model.Settings.CustomWallpaperPath); Assert.Equal(NewBytes, model.WallpaperBytes); Assert.Empty(files.Deleted);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task FailedChangeDoesNotDiscardPendingStartupReadOfExistingWallpaper(bool restore)
    {
        var read = new TaskCompletionSource<byte[]?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var files = new WallpaperFixture
        {
            ReadHandler = _ => read.Task,
            CaptureHandler = _ => Task.FromException<string>(new IOException("Capture failed."))
        };
        var model = Model(OldPath, files); var startup = model.InitializeWallpaperAsync(); OpenSettings(model);
        model.SaveWallpaperAsync = _ => Task.FromException(new IOException("Restore save failed."));
        Assert.False(restore ? await model.RestoreWallpaperAsync() : await model.CaptureWallpaperAsync("chosen.png"));
        read.SetResult(OldBytes); await startup;
        Assert.Equal(OldPath, model.Settings.CustomWallpaperPath); Assert.Equal(OldBytes, model.WallpaperBytes);
        Assert.Empty(files.Deleted); Assert.False(model.IsSavingLayout);
    }

    [Fact]
    public async Task LateStartupReadCannotReplaceRestoredDefaultWallpaper()
    {
        var read = new TaskCompletionSource<byte[]?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var files = new WallpaperFixture { ReadHandler = _ => read.Task }; var model = Model(OldPath, files);
        var startup = model.InitializeWallpaperAsync(); OpenSettings(model); model.SaveWallpaperAsync = _ => Task.CompletedTask;
        Assert.True(await model.RestoreWallpaperAsync()); read.SetResult(OldBytes); await startup;
        Assert.Null(model.Settings.CustomWallpaperPath); Assert.Null(model.WallpaperBytes); Assert.False(model.HasCustomWallpaper);
    }

    [Fact]
    public async Task ExistingSchemaOneSettingsWithoutWallpaperFieldKeepDefaultAndUnknownData()
    {
        var root = Path.GetFullPath(Path.Combine(Environment.GetEnvironmentVariable("NEBULA_TEST_ROOT") ?? "work/test-data", "legacy-wallpaper-settings-" + Guid.NewGuid().ToString("N")));
        Directory.CreateDirectory(root); var database = Path.Combine(root, "test.db"); var store = new SqliteLauncherStore(database); await store.InitializeAsync();
        using (var connection = new SqliteConnection("Data Source=" + database))
        {
            connection.Open(); using var command = connection.CreateCommand(); command.CommandText = "INSERT INTO settings (id, payload) VALUES (1, $payload)";
            command.Parameters.AddWithValue("$payload", """{"TransparencyPercent":31,"FutureSettings":{"Keep":true}}"""); command.ExecuteNonQuery();
        }
        var settings = (await store.LoadSettingsAsync())!; Assert.Null(settings.CustomWallpaperPath); Assert.Equal(31, settings.TransparencyPercent);
        Assert.True(settings.AdditionalData!["FutureSettings"].GetProperty("Keep").GetBoolean());
        var files = new WallpaperFixture(); var model = Model(files: files, settings: settings); await model.InitializeWallpaperAsync();
        Assert.Null(model.WallpaperBytes); Assert.False(model.HasCustomWallpaper); Assert.Empty(files.Reads);
    }

    [Fact]
    public async Task SettingsPersistWallpaperWithinSchemaOneAndRetainAllOtherKnownAndUnknownFields()
    {
        var root = Path.GetFullPath(Path.Combine(Environment.GetEnvironmentVariable("NEBULA_TEST_ROOT") ?? "work/test-data", "wallpaper-settings-" + Guid.NewGuid().ToString("N")));
        Directory.CreateDirectory(root); var database = Path.Combine(root, "test.db"); var store = new SqliteLauncherStore(database); await store.InitializeAsync();
        var settings = JsonSerializer.Deserialize<LauncherSettings>("""
            {"CustomWallpaperPath":"wallpapers/old.png","TransparencyPercent":37,"CenterCursorOnOpen":false,
             "ScreenFlipEnabled":false,"ScreenLockEnabled":true,"AutoSyncSources":true,
             "RecentApplicationIds":["a","b"],"MediaLibraryInitialized":true,
             "MediaLibrary":[{"Id":"folder","Name":"Fixture folder","Path":"C:\\Fixture","FutureFolder":41}],
             "Sources":[{"Id":"fixture","Name":"Fixture source","DirectoryPath":"C:\\Fixture","CategoryId":"g","FutureSource":42}],
             "ProxyConnection":{"Endpoint":"http://127.0.0.1:9090","ProtectedSecret":"protected-fixture","FutureProxy":43},
             "FutureSettings":{"Keep":true}}
            """)!;
        await store.SaveSettingsAsync(settings); var model = Model(OldPath, new WallpaperFixture(), settings); await model.InitializeWallpaperAsync(); OpenSettings(model);
        model.SaveWallpaperAsync = async path => { var current = (await store.LoadSettingsAsync())!; await store.SaveSettingsAsync(current with { CustomWallpaperPath = path }); };
        Assert.True(await model.CaptureWallpaperAsync("chosen.png"));
        var reloaded = (await new SqliteLauncherStore(database).LoadSettingsAsync())!;
        Assert.Equal(NewPath, reloaded.CustomWallpaperPath); Assert.Equal(37, reloaded.TransparencyPercent); Assert.False(reloaded.CenterCursorOnOpen);
        Assert.False(reloaded.ScreenFlipEnabled); Assert.True(reloaded.ScreenLockEnabled); Assert.True(reloaded.AutoSyncSources);
        Assert.Equal(new[] { "a", "b" }, reloaded.RecentApplicationIds); Assert.True(reloaded.MediaLibraryInitialized);
        Assert.Equal(41, Assert.Single(reloaded.MediaLibrary).AdditionalData!["FutureFolder"].GetInt32());
        Assert.Equal(42, Assert.Single(reloaded.Sources).AdditionalData!["FutureSource"].GetInt32());
        Assert.Equal("http://127.0.0.1:9090", reloaded.ProxyConnection.Endpoint); Assert.Equal("protected-fixture", reloaded.ProxyConnection.ProtectedSecret);
        Assert.Equal(43, reloaded.ProxyConnection.AdditionalData!["FutureProxy"].GetInt32()); Assert.True(reloaded.AdditionalData!["FutureSettings"].GetProperty("Keep").GetBoolean());
        Assert.True(await model.RestoreWallpaperAsync()); Assert.Null((await store.LoadSettingsAsync())!.CustomWallpaperPath);
        using var connection = new SqliteConnection("Data Source=" + database); connection.Open(); using var command = connection.CreateCommand();
        command.CommandText = "PRAGMA user_version"; Assert.Equal(1L, command.ExecuteScalar());
        var restarted = Model(settings: (await store.LoadSettingsAsync())!); await restarted.InitializeWallpaperAsync(); Assert.Null(restarted.WallpaperBytes);
    }

    private static MainViewModel Model(string? path = null, WallpaperFixture? files = null, LauncherSettings? settings = null)
    {
        var catalog = new CatalogSnapshot([new("g", "应用", "#73A6BB")], [new("a", "Alpha", "g", "fixture", new(LaunchTargetKind.Executable, @"C:\Fixture\a.exe"))]);
        var model = new MainViewModel(catalog, settings ?? new() { CustomWallpaperPath = path, TransparencyPercent = 37, ScreenFlipEnabled = false }, new HoneycombLayoutEngine(), new NoLaunch(), true);
        model.WallpaperStore = files ?? new WallpaperFixture(); return model;
    }

    private static void OpenSettings(MainViewModel model) { model.Open(); Assert.True(model.OpenSettings()); }
    private static TaskCompletionSource Completion() => new(TaskCreationOptions.RunContinuationsAsynchronously);
    private sealed class NoLaunch : IApplicationLauncher { public void Launch(LauncherItem item) => throw new InvalidOperationException("Wallpaper tests must not launch applications."); }

    private sealed class WallpaperFixture : IWallpaperStore
    {
        public List<string> Captures { get; } = [];
        public List<string> Reads { get; } = [];
        public List<string> Deleted { get; } = [];
        public Func<string, Task<string>>? CaptureHandler { get; set; }
        public Func<string, Task<byte[]?>>? ReadHandler { get; set; }
        public Func<string, Task>? DeleteHandler { get; set; }
        public Task<string> CaptureAsync(string sourcePath, CancellationToken cancellationToken = default)
        { Captures.Add(sourcePath); return CaptureHandler?.Invoke(sourcePath) ?? Task.FromResult(NewPath); }
        public Task<byte[]?> ReadAsync(string storedPath, CancellationToken cancellationToken = default)
        { Reads.Add(storedPath); return ReadHandler?.Invoke(storedPath) ?? Task.FromResult<byte[]?>(storedPath == OldPath ? OldBytes : NewBytes); }
        public Task DeleteAsync(string storedPath, CancellationToken cancellationToken = default)
        { Deleted.Add(storedPath); return DeleteHandler?.Invoke(storedPath) ?? Task.CompletedTask; }
    }
}

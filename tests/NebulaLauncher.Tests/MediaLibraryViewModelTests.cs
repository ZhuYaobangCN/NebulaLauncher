using System.Text.Json;
using NebulaLauncher.App.ViewModels;
using NebulaLauncher.Application.Contracts;
using NebulaLauncher.Core.Interaction;
using NebulaLauncher.Core.Layout;
using NebulaLauncher.Core.Models;

namespace NebulaLauncher.Tests;

public sealed class MediaLibraryViewModelTests
{
    [Fact]
    public async Task MediaLibraryEditsSaveBeforeDisplayAndKeepUnknownFieldsAndOtherSettings()
    {
        var model = Model(); model.Open(); model.OpenSettings();
        var saves = new List<IReadOnlyList<MediaFolderEntry>>();
        model.SaveMediaLibrary = entries => { saves.Add(entries); return Task.CompletedTask; };
        Assert.True(await model.RenameMediaFolderAsync("pictures", "我的图片"));
        Assert.Equal("我的图片", model.MediaFolders[0].Name);
        Assert.Equal(7, model.MediaFolders[0].AdditionalData!["futureFolder"].GetInt32());
        Assert.True(await model.MoveMediaFolderAsync("pictures", 1));
        Assert.Equal(new[] { "videos", "pictures" }, model.MediaFolders.Select(entry => entry.Id));
        Assert.True(await model.AddMediaFolderAsync("chosen", "常用资料"));
        Assert.Equal(@"D:\Fixture\chosen", model.MediaFolders[^1].Path);
        Assert.True(await model.RemoveMediaFolderAsync("videos"));
        Assert.Equal(4, saves.Count);
        Assert.True(model.Settings.MediaLibraryInitialized);
        Assert.Equal("keep", model.Settings.AdditionalData!["futureSettings"].GetString());
        Assert.Equal(20, model.Settings.TransparencyPercent);
        Assert.True(model.IsSettingsOpen);
    }

    [Fact]
    public async Task PendingSaveExposesOnlyCommittedFoldersAndRejectsRepeatedChanges()
    {
        var model = Model(); model.Open(); model.OpenSettings();
        var oldFolders = model.MediaFolders;
        var pending = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var calls = 0;
        model.SaveMediaLibrary = _ => { calls++; entered.TrySetResult(); return pending.Task; };
        var saving = model.AddMediaFolderAsync("chosen", "新目录");
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.True(model.IsSavingLayout); Assert.False(model.CanManageMediaLibrary);
        Assert.Same(oldFolders, model.MediaFolders);
        Assert.False(await model.AddMediaFolderAsync("other", "其他"));
        Assert.False(await model.RemoveMediaFolderAsync("pictures"));
        Assert.False(await model.RenameMediaFolderAsync("videos", "新名称"));
        Assert.False(await model.MoveMediaFolderAsync("videos", -1));
        Assert.Equal(1, calls);
        model.SaveTransparencyAsync = _ => Task.CompletedTask;
        await model.SetTransparencyAsync(42);
        pending.SetResult(); Assert.True(await saving);
        Assert.Equal(3, model.MediaFolders.Count); Assert.Equal(42, model.Settings.TransparencyPercent);
        Assert.True(model.CanManageMediaLibrary); Assert.False(model.IsSavingLayout);
    }

    [Fact]
    public async Task FailedSaveKeepsOriginalFoldersAndCanBeRetried()
    {
        var model = Model(); model.Open(); model.OpenSettings();
        var previous = model.MediaFolders;
        model.SaveMediaLibrary = _ => throw new IOException("fixture media write failed");
        Assert.False(await model.RemoveMediaFolderAsync("pictures"));
        Assert.Same(previous, model.MediaFolders); Assert.True(model.IsSettingsOpen);
        Assert.False(model.IsSavingLayout); Assert.Contains("fixture media write failed", model.Status);
        model.SaveMediaLibrary = _ => Task.CompletedTask;
        Assert.True(await model.RemoveMediaFolderAsync("pictures"));
        Assert.Single(model.MediaFolders);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task LateSuccessfulEditDoesNotReopenClosedSettingsOrHiddenScene(bool hide)
    {
        var model = Model(); model.Open(); model.OpenSettings();
        var pending = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        model.SaveMediaLibrary = _ => pending.Task;
        var saving = model.RemoveMediaFolderAsync("pictures");
        if (hide) model.Hide(); else model.CloseSettings();
        pending.SetResult(); Assert.True(await saving);
        Assert.False(model.IsSettingsOpen);
        Assert.Equal(hide ? LauncherStage.Hidden : LauncherStage.Overview, model.Session.Stage);
        Assert.Single(model.MediaFolders);
        Assert.False(model.CanManageMediaLibrary);
    }

    [Fact]
    public async Task FinalRemovalIsPersistedAndDoesNotReinsertDefaultEntries()
    {
        var model = Model(); model.Open(); model.OpenSettings();
        model.SaveMediaLibrary = _ => Task.CompletedTask;
        Assert.True(await model.RemoveMediaFolderAsync("pictures"));
        Assert.True(await model.RemoveMediaFolderAsync("videos"));
        Assert.Empty(model.MediaFolders); Assert.False(model.HasMediaFolders);
        Assert.Equal(0, model.MediaRailWidth); Assert.True(model.Settings.MediaLibraryInitialized);
        model.CloseSettings(); model.Hide(); model.Open();
        Assert.Empty(model.MediaFolders);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SlowFolderValidationKeepsTheSceneResponsiveAndCannotAddAfterItsEditorClosed(bool hide)
    {
        using var opener = new BlockingValidator(); var model = Model(opener: opener); model.Open(); model.OpenSettings();
        var saved = 0;
        model.SaveMediaLibrary = _ => { saved++; return Task.CompletedTask; };
        var adding = model.AddMediaFolderAsync(@"D:\Fixture\SlowShare", "网络资料");
        await opener.Entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.True(model.IsSavingLayout); Assert.False(model.CanManageMediaLibrary);
        if (hide) model.Hide(); else model.CloseSettings();
        opener.Release.Set(); Assert.False(await adding);
        Assert.Equal(0, saved); Assert.Equal(2, model.MediaFolders.Count);
        Assert.False(model.IsSavingLayout); Assert.False(model.IsSettingsOpen);
    }

    [Fact]
    public async Task ReplacingTheOpenerWhileAnOpenIsPendingDoesNotRedirectTheExistingRequest()
    {
        using var opener = new BlockingOpener(); var model = Model(opener: opener); model.Open();
        var opening = model.OpenMediaFolderAsync(model.MediaFolders[0]);
        await opener.Entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var replacement = new RecordingOpener(); model.MediaFolderOpener = replacement;
        opener.Release.Set(); Assert.True(await opening);
        Assert.Equal(1, opener.OpenCount); Assert.Empty(replacement.Opened);
    }

    [Fact]
    public async Task ExplicitActivationOpensOnlyTheConfiguredFolderAndHidesLauncher()
    {
        var opener = new RecordingOpener(); var model = Model(opener: opener); model.Open();
        Assert.True(await model.OpenMediaFolderAsync(model.MediaFolders[0]));
        Assert.Equal(new[] { @"D:\Fixture\Pictures" }, opener.Opened);
        Assert.Equal(LauncherStage.Hidden, model.Session.Stage);
        Assert.Equal(2, model.MediaFolders.Count);
    }

    [Fact]
    public async Task UnavailableFolderKeepsItsEntryAndSceneAfterFailedActivation()
    {
        var opener = new RecordingOpener { Failure = new DirectoryNotFoundException("fixture media offline") };
        var model = Model(opener: opener); model.Open(); model.SearchInitial('A');
        var previous = model.MediaFolders;
        Assert.False(await model.OpenMediaFolderAsync(model.MediaFolders[0]));
        Assert.Same(previous, model.MediaFolders);
        Assert.Equal(LauncherStage.Search, model.Session.Stage);
        Assert.Equal('A', model.Session.SearchInitial);
        Assert.Contains("fixture media offline", model.Status);
        Assert.True(model.CanOpenMediaFolders);
    }

    [Fact]
    public async Task SettingsEditingAndHiddenContextsCannotOpenMediaFolders()
    {
        var opener = new RecordingOpener(); var model = Model(opener: opener); model.Open();
        var folder = model.MediaFolders[0];
        model.OpenSettings(); Assert.False(await model.OpenMediaFolderAsync(folder));
        model.CloseSettings(); model.ToggleEditing(); Assert.False(await model.OpenMediaFolderAsync(folder));
        model.ToggleEditing(); model.Hide(); Assert.False(await model.OpenMediaFolderAsync(folder));
        Assert.Empty(opener.Opened);
        model.Open();
        Assert.False(await model.OpenMediaFolderAsync(folder with { Id = "forged" }));
        Assert.False(await model.OpenMediaFolderAsync(folder with { Path = @"D:\Other" }));
        Assert.Empty(opener.Opened);
    }

    [Fact]
    public async Task DemoNeverChecksOrOpensRealMediaDirectoriesOnActivation()
    {
        var opener = new RecordingOpener { Failure = new InvalidOperationException("No media IO in demo") };
        var model = Model(true, opener); model.Open();
        Assert.False(await model.OpenMediaFolderAsync(model.MediaFolders[0]));
        Assert.Empty(opener.Opened);
        Assert.Equal(LauncherStage.Overview, model.Session.Stage);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task InFlightFolderActivationRejectsOtherActionsAndDoesNotHideAReopenedSession(bool hideFirst)
    {
        using var opener = new BlockingOpener(); var model = Model(opener: opener); model.Open();
        var opening = model.OpenMediaFolderAsync(model.MediaFolders[0]);
        await opener.Entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.False(model.IsSceneInteractive); Assert.False(model.CanOpenMediaFolders);
        Assert.False(await model.OpenMediaFolderAsync(model.MediaFolders[1]));
        if (hideFirst) model.Hide();
        model.Open();
        opener.Release.Set(); Assert.True(await opening);
        Assert.Equal(LauncherStage.Overview, model.Session.Stage);
        Assert.True(model.IsSceneInteractive); Assert.True(model.CanOpenMediaFolders);
        Assert.Equal(1, opener.OpenCount);
    }

    [Fact]
    public void LibraryInsetPreservesScreenCenterAndNeverPersistsAPlatformLayoutConstraint()
    {
        var model = Model(); model.Open(); model.SetViewport(new(640, 360));
        Assert.Equal(60, model.MediaRailWidth);
        Assert.All(model.Tiles, tile =>
        {
            var leftEdge = tile.Placement.Center.X - Math.Sqrt(3) * tile.Placement.Radius / 2;
            Assert.True(leftEdge >= model.MediaRailWidth + 24);
            var x = Math.Abs(tile.Placement.Center.X - 320);
            var y = Math.Abs(tile.Placement.Center.Y - 180);
            Assert.False(x <= Math.Sqrt(3) * tile.Placement.Radius / 2 && y <= tile.Placement.Radius - x / Math.Sqrt(3));
        });
        Assert.Equal(0, model.Settings.Layout.LeftInset);
        Assert.DoesNotContain("LeftInset", JsonSerializer.Serialize(model.Settings));
    }

    private static MainViewModel Model(bool demo = false, IMediaFolderOpener? opener = null)
    {
        var catalog = new CatalogSnapshot([new("work", "办公", "#63D9DC"), new("play", "娱乐", "#BBACED")],
            [new("alpha", "Alpha", "work", "fixture", new(LaunchTargetKind.Executable, @"D:\Fixture\NeverRun.exe"), true)]);
        var settings = new LauncherSettings
        {
            MediaLibraryInitialized = true,
            MediaLibrary =
            [
                new("pictures", "图片", @"D:\Fixture\Pictures")
                { AdditionalData = new() { ["futureFolder"] = JsonSerializer.SerializeToElement(7) } },
                new("videos", "视频", @"D:\Fixture\Videos")
            ],
            AdditionalData = new() { ["futureSettings"] = JsonSerializer.SerializeToElement("keep") }
        };
        return new(catalog, settings, new HoneycombLayoutEngine(), new NoLaunch(), demo) { MediaFolderOpener = opener ?? new RecordingOpener() };
    }

    private sealed class NoLaunch : IApplicationLauncher
    { public void Launch(LauncherItem item) => throw new InvalidOperationException("Media-library tests cannot launch applications."); }
    private class RecordingOpener : IMediaFolderOpener
    {
        public List<string> Opened { get; } = [];
        public Exception? Failure;
        public string NormalizeDirectory(string path, bool requireExists = true) => @"D:\Fixture\" + path;
        public void Open(string path) { if (Failure is not null) throw Failure; Opened.Add(path); }
    }
    private sealed class BlockingOpener : IMediaFolderOpener, IDisposable
    {
        public TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public ManualResetEventSlim Release { get; } = new();
        public int OpenCount;
        public string NormalizeDirectory(string path, bool requireExists = true) => path;
        public void Open(string path)
        {
            Interlocked.Increment(ref OpenCount); Entered.TrySetResult();
            if (!Release.Wait(TimeSpan.FromSeconds(5))) throw new TimeoutException("Media fixture was not released.");
        }
        public void Dispose() { Release.Set(); Release.Dispose(); }
    }
    private sealed class BlockingValidator : IMediaFolderOpener, IDisposable
    {
        public TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public ManualResetEventSlim Release { get; } = new();
        public string NormalizeDirectory(string path, bool requireExists = true)
        {
            Entered.TrySetResult();
            if (!Release.Wait(TimeSpan.FromSeconds(5))) throw new TimeoutException("Media validation fixture was not released.");
            return path;
        }
        public void Open(string path) => throw new InvalidOperationException("Validation must not open a folder.");
        public void Dispose() { Release.Set(); Release.Dispose(); }
    }
}

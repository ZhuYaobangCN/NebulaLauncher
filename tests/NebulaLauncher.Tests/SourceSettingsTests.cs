using System.Text.Json;
using NebulaLauncher.App.ViewModels;
using NebulaLauncher.Application.Catalog;
using NebulaLauncher.Application.Contracts;
using NebulaLauncher.Core.Interaction;
using NebulaLauncher.Core.Layout;
using NebulaLauncher.Core.Models;

namespace NebulaLauncher.Tests;

public sealed class SourceSettingsTests
{
    private const string CanonicalDirectory = @"D:\Fixture\Programs";

    [Fact]
    public async Task AddingAndRemovingCanonicalDirectoryOnlyChangesSourceSettings()
    {
        var model = Model(); var initialTiles = model.Tiles;
        var changes = new List<IReadOnlyList<ApplicationSource>>();
        model.NormalizeSourceDirectory = path => { Assert.Equal("chosen-path", path); return CanonicalDirectory; };
        model.SaveSourceSettings = (sources, enabled) =>
        { Assert.False(enabled); changes.Add(sources); return Task.CompletedTask; };
        Assert.True(await model.AddSourceDirectoryAsync("chosen-path"));
        var added = Assert.Single(model.Settings.Sources, s => s.Id.StartsWith("folder:", StringComparison.Ordinal));
        Assert.Equal(CanonicalDirectory, added.DirectoryPath); Assert.Equal("Programs", added.Name);
        Assert.Equal(FunctionalCategories.Other, added.CategoryId);
        Assert.True(model.SourceEntries.Single(s => s.Id == added.Id).CanRemove);
        Assert.Same(initialTiles, model.Tiles); // Stopping a source never deletes cached launcher entries.
        Assert.True(await model.RemoveSourceDirectoryAsync(added.Id));
        Assert.Equal(2, model.Settings.Sources.Count); Assert.Equal(2, changes.Count);
        Assert.Same(initialTiles, model.Tiles); Assert.True(model.IsSettingsOpen);
    }

    [Fact]
    public async Task DefaultSourcesDuplicatesAndInvalidPathsNeverReachPersistence()
    {
        var settings = InitialSettings() with
        { Sources = [.. InitialSettings().Sources, new("folder:existing", "Programs", CanonicalDirectory, FunctionalCategories.Other)] };
        var model = Model(settings);
        model.SaveSourceSettings = (_, _) => throw new Xunit.Sdk.XunitException("Rejected source settings reached persistence.");
        Assert.All(model.SourceEntries.Where(s => s.Id.StartsWith("start-menu-", StringComparison.Ordinal)), s => Assert.False(s.CanRemove));
        Assert.False(await model.RemoveSourceDirectoryAsync("start-menu-user"));
        Assert.False(await model.RemoveSourceDirectoryAsync("start-menu-common"));
        Assert.False(await model.RemoveSourceDirectoryAsync("missing"));
        model.NormalizeSourceDirectory = _ => @"d:/fixture/programs/";
        Assert.False(await model.AddSourceDirectoryAsync("duplicate-selected-path"));
        model.NormalizeSourceDirectory = _ => throw new ArgumentException("fixture invalid path");
        Assert.False(await model.AddSourceDirectoryAsync("invalid-selected-path"));
        Assert.Equal(settings.Sources, model.Settings.Sources);
        Assert.False(model.IsSavingLayout);
        Assert.Contains("fixture invalid path", model.Status);
    }

    [Fact]
    public async Task AutoSyncFailureRollsBackTheToggleAndCanBeRetried()
    {
        var model = Model(); var originalSources = model.Settings.Sources;
        model.SaveSourceSettings = (_, _) => throw new IOException("fixture source write failure");
        Assert.False(await model.SetSourceAutoSyncAsync(true));
        Assert.False(model.AutoSyncSourcesEnabled); Assert.Same(originalSources, model.Settings.Sources);
        Assert.False(model.IsSavingLayout); Assert.True(model.CanChangeSources);
        Assert.Contains("fixture source write failure", model.Status);
        var saves = 0;
        model.SaveSourceSettings = (sources, enabled) =>
        { Assert.Same(originalSources, sources); Assert.True(enabled); saves++; return Task.CompletedTask; };
        Assert.True(await model.SetSourceAutoSyncAsync(true));
        Assert.True(model.AutoSyncSourcesEnabled);
        Assert.False(await model.SetSourceAutoSyncAsync(true)); // An unchanged toggle performs no write.
        Assert.Equal(1, saves);
    }

    [Fact]
    public async Task PendingSaveRejectsConcurrentSourceChangesAndExposesOnlyCommittedSettings()
    {
        var model = Model();
        var pending = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var calls = 0; var normalized = 0;
        model.NormalizeSourceDirectory = _ => { normalized++; return CanonicalDirectory; };
        model.SaveSourceSettings = (_, _) => { calls++; return pending.Task; };
        var saving = model.AddSourceDirectoryAsync("fixture-path");
        Assert.True(model.IsSavingLayout); Assert.False(model.CanChangeSources);
        Assert.Equal(2, model.SourceEntries.Count); Assert.False(model.AutoSyncSourcesEnabled);
        Assert.False(await model.AddSourceDirectoryAsync("another-path"));
        Assert.False(await model.SetSourceAutoSyncAsync(true));
        Assert.False(await model.RemoveSourceDirectoryAsync("start-menu-user"));
        Assert.Equal(1, normalized); Assert.Equal(1, calls);
        pending.SetResult();
        Assert.True(await saving); Assert.Equal(3, model.SourceEntries.Count);
        Assert.True(model.CanChangeSources); Assert.False(model.IsSavingLayout);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task LateSuccessfulSaveDoesNotReopenClosedSettingsOrHiddenLauncher(bool hide)
    {
        var model = Model();
        var pending = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        IReadOnlyList<ApplicationSource>? saved = null;
        model.NormalizeSourceDirectory = _ => CanonicalDirectory;
        model.SaveSourceSettings = async (sources, _) => { await pending.Task; saved = sources; };
        var saving = model.AddSourceDirectoryAsync("fixture-path");
        if (hide) model.Hide(); else model.CloseSettings();
        Assert.False(model.CanChangeSources);
        pending.SetResult(); Assert.True(await saving);
        Assert.NotNull(saved); Assert.Equal(saved, model.Settings.Sources);
        Assert.Equal(3, model.SourceEntries.Count); Assert.False(model.IsSettingsOpen);
        Assert.Equal(hide ? LauncherStage.Hidden : LauncherStage.Overview, model.Session.Stage);
        Assert.False(model.CanChangeSources); Assert.False(model.IsSavingLayout);
    }

    [Fact]
    public async Task SourceSaveRetainsConcurrentAppearanceProxyUpdatesAndUnknownJson()
    {
        var settings = InitialSettings() with
        {
            AdditionalData = new() { ["futureSettings"] = JsonSerializer.SerializeToElement("keep") },
            ProxyConnection = new()
            {
                Endpoint = "http://127.0.0.1:9097", ProtectedSecret = "fixture-encrypted-secret",
                AdditionalData = new() { ["futureConnection"] = JsonSerializer.SerializeToElement(8) }
            }
        };
        var model = Model(settings);
        var pending = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        model.SaveSourceSettings = (_, _) => pending.Task;
        var saving = model.SetSourceAutoSyncAsync(true);
        model.SaveTransparencyAsync = _ => Task.CompletedTask;
        await model.SetTransparencyAsync(47);
        model.SaveProxyConnection = _ => Task.CompletedTask;
        model.Network.Endpoint = "http://127.0.0.1:9098";
        Assert.True(await model.Network.SaveConnectionAsync("", false));
        pending.SetResult(); Assert.True(await saving);
        Assert.True(model.AutoSyncSourcesEnabled); Assert.Equal(47, model.Settings.TransparencyPercent);
        Assert.Equal("http://127.0.0.1:9098", model.Settings.ProxyConnection.Endpoint);
        Assert.Equal("fixture-encrypted-secret", model.Settings.ProxyConnection.ProtectedSecret);
        Assert.Equal("keep", model.Settings.AdditionalData!["futureSettings"].GetString());
        Assert.Equal(8, model.Settings.ProxyConnection.AdditionalData!["futureConnection"].GetInt32());
        Assert.Equal(11, model.Settings.Sources[0].AdditionalData!["futureSource"].GetInt32());
    }

    private static LauncherSettings InitialSettings() => new()
    {
        Sources =
        [
            new("start-menu-user", "个人开始菜单", @"C:\Fixture\User", FunctionalCategories.Other)
            { AdditionalData = new() { ["futureSource"] = JsonSerializer.SerializeToElement(11) } },
            new("start-menu-common", "公共开始菜单", @"C:\Fixture\Common", FunctionalCategories.Other)
        ]
    };

    private static MainViewModel Model(LauncherSettings? settings = null)
    {
        var catalog = new CatalogSnapshot([new("g", "Fixture category", "#63D9DC")],
            [new("a", "Never started", "g", "folder:old", new(LaunchTargetKind.Executable, "fixture-never-run.exe"))]);
        var model = new MainViewModel(catalog, settings ?? InitialSettings(), new HoneycombLayoutEngine(), new NoLaunch(), false);
        model.Open(); Assert.True(model.OpenSettings()); return model;
    }
    private sealed class NoLaunch : IApplicationLauncher
    { public void Launch(LauncherItem item) => throw new InvalidOperationException("Never execute source settings fixtures."); }
}

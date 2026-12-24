using System.Text.Json;
using NebulaLauncher.Application.Catalog;
using NebulaLauncher.Core.Models;
using NebulaLauncher.Infrastructure.Windows.Persistence;

namespace NebulaLauncher.Tests;

public sealed class MediaLibraryPolicyTests
{
    [Fact]
    public void AddedFoldersOwnTheirIdentityAndUseTheFolderNameWhenNoNameWasSupplied()
    {
        var previous = Entries();
        var added = MediaLibraryPolicy.Add(previous, @"D:\Media\Music\", "  我的音乐  ");
        Assert.Equal(3, added.Count);
        Assert.Equal(2, previous.Count);
        Assert.Same(previous[0], added[0]);
        Assert.StartsWith("media:", added[2].Id);
        Assert.NotEqual(previous[0].Id, added[2].Id);
        Assert.Equal("我的音乐", added[2].Name);
        Assert.Equal(@"D:\Media\Music\", added[2].Path);
        var fallback = Assert.Single(MediaLibraryPolicy.Add([], @"D:\Media\Documents\"));
        Assert.Equal("Documents", fallback.Name);
    }

    [Theory]
    [InlineData(@"d:/media/pictures/")]
    [InlineData(@"D:\MEDIA\PICTURES")]
    public void DuplicateCanonicalPathsAreRejected(string path) =>
        Assert.Throws<ArgumentException>(() => MediaLibraryPolicy.Add(Entries(), path, "其他名称"));

    [Theory]
    [InlineData("")]
    [InlineData("  ")]
    [InlineData("测试\n名称")]
    [InlineData(" Pictures ")]
    [InlineData("videos")]
    public void InvalidOrDuplicateRenameNeverChangesExistingEntries(string name)
    {
        var previous = Entries();
        var targetId = name.Trim().Equals("Pictures", StringComparison.OrdinalIgnoreCase) ? "videos" : "pictures";
        Assert.Throws<ArgumentException>(() => MediaLibraryPolicy.Rename(previous, targetId, name));
        Assert.Equal("Pictures", previous[0].Name);
        Assert.Equal("Videos", previous[1].Name);
    }

    [Fact]
    public void DuplicateAddedNamesAndLongNamesAreRejected()
    {
        Assert.Throws<ArgumentException>(() => MediaLibraryPolicy.Add(Entries(), @"D:\New", "pictures"));
        Assert.Throws<ArgumentException>(() => MediaLibraryPolicy.Add([], @"D:\New", new string('名', 41)));
        Assert.Throws<ArgumentException>(() => MediaLibraryPolicy.Rename(Entries(), "pictures", new string('名', 41)));
        Assert.Equal(new string('名', 40), Assert.Single(MediaLibraryPolicy.Add([], @"D:\New", new string('名', 40))).Name);
    }

    [Fact]
    public void SuggestedFolderNamesRemainEditableWhenDifferentPathsShareTheSameLeafName()
    {
        var previous = Entries();
        var added = MediaLibraryPolicy.Add(previous, @"E:\Other\Pictures");
        Assert.Equal("Pictures (2)", added[^1].Name);
        Assert.Equal("Pictures (3)", MediaLibraryPolicy.Add(added, @"F:\Another\Pictures")[^1].Name);
        var longName = new string('名', 55);
        Assert.Equal(40, Assert.Single(MediaLibraryPolicy.Add([], @"D:\" + longName)).Name.Length);
    }

    [Fact]
    public void RenameAndReorderingPreserveIdentityPathAndUnknownFields()
    {
        var previous = Entries();
        var renamed = MediaLibraryPolicy.Rename(previous, "pictures", "  图片素材  ");
        Assert.Equal("pictures", renamed[0].Id);
        Assert.Equal(previous[0].Path, renamed[0].Path);
        Assert.Same(previous[0].AdditionalData, renamed[0].AdditionalData);
        var moved = MediaLibraryPolicy.MoveBy(renamed, "pictures", 1);
        Assert.Equal(new[] { "videos", "pictures" }, moved.Select(entry => entry.Id));
        Assert.Same(renamed[0], moved[1]);
        Assert.Same(moved, MediaLibraryPolicy.MoveBy(moved, "pictures", 1));
        var front = MediaLibraryPolicy.Move(moved, "pictures", 0);
        Assert.Equal("pictures", front[0].Id);
        var remaining = MediaLibraryPolicy.Remove(front, "pictures");
        Assert.Same(previous[1], Assert.Single(remaining));
        Assert.Equal("Pictures", previous[0].Name);
        Assert.Equal(2, previous.Count);
    }

    [Fact]
    public void RemovedAndUnknownIdentitiesCannotEditAnotherEntry()
    {
        var entries = Entries();
        Assert.Throws<ArgumentException>(() => MediaLibraryPolicy.Rename(entries, "missing", "新名称"));
        Assert.Throws<ArgumentException>(() => MediaLibraryPolicy.Remove(entries, "missing"));
        Assert.Throws<ArgumentException>(() => MediaLibraryPolicy.Move(entries, "missing", 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => MediaLibraryPolicy.Move(entries, "pictures", -1));
        Assert.Throws<ArgumentOutOfRangeException>(() => MediaLibraryPolicy.Move(entries, "pictures", 2));
        Assert.Empty(MediaLibraryPolicy.Remove(MediaLibraryPolicy.Remove(entries, "pictures"), "videos"));
    }

    [Fact]
    public async Task SettingsReloadRetainsFolderOrderUnavailablePathsAndUnknownJsonWithoutChangingSchema()
    {
        var root = Environment.GetEnvironmentVariable("NEBULA_TEST_ROOT") ?? Path.Combine(AppContext.BaseDirectory, "test-data");
        var directory = Path.Combine(root, "media-library", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        var database = Path.Combine(directory, "launcher.db");
        var store = new SqliteLauncherStore(database);
        await store.InitializeAsync();
        var settings = new LauncherSettings
        {
            MediaLibrary = MediaLibraryPolicy.Move(Entries(), "videos", 0),
            MediaLibraryInitialized = true,
            TransparencyPercent = 33,
            AdditionalData = new() { ["futureSetting"] = JsonSerializer.SerializeToElement(new { retain = true }) },
            Sources = [new("fixture", "Fixture", @"D:\Fixture\Sources", "other")],
            ProxyConnection = new() { Endpoint = "http://127.0.0.1:9098", ProtectedSecret = "fixture-ciphertext" }
        };
        await store.SaveSettingsAsync(settings);
        var restarted = new SqliteLauncherStore(database);
        await restarted.InitializeAsync();
        var restored = await restarted.LoadSettingsAsync();
        Assert.NotNull(restored);
        Assert.True(restored.MediaLibraryInitialized);
        Assert.Equal(new[] { "videos", "pictures" }, restored.MediaLibrary.Select(entry => entry.Id));
        Assert.Equal(@"D:\Media\Pictures", restored.MediaLibrary[1].Path);
        Assert.Equal("kept", restored.MediaLibrary[1].AdditionalData!["futureFolder"].GetProperty("value").GetString());
        Assert.True(restored.AdditionalData!["futureSetting"].GetProperty("retain").GetBoolean());
        Assert.Equal(settings.TransparencyPercent, restored.TransparencyPercent);
        Assert.Equal(settings.ProxyConnection, restored.ProxyConnection);
        Assert.Equal(settings.Sources[0].Id, restored.Sources[0].Id);
        using var connection = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={database}");
        await connection.OpenAsync();
        using var command = connection.CreateCommand();
        command.CommandText = "PRAGMA user_version;";
        Assert.Equal(1L, await command.ExecuteScalarAsync());
        await restarted.SaveSettingsAsync(restored with { MediaLibrary = [] });
        var empty = await new SqliteLauncherStore(database).LoadSettingsAsync();
        Assert.NotNull(empty);
        Assert.True(empty.MediaLibraryInitialized);
        Assert.Empty(empty.MediaLibrary);
    }

    private static IReadOnlyList<MediaFolderEntry> Entries() =>
    [
        new("pictures", "Pictures", @"D:\Media\Pictures")
        { AdditionalData = new() { ["futureFolder"] = JsonSerializer.SerializeToElement(new { value = "kept" }) } },
        new("videos", "Videos", @"D:\Media\Videos")
    ];
}

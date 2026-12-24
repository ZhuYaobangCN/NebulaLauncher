using System.Text.Json;
using Microsoft.Data.Sqlite;
using NebulaLauncher.Application.Catalog;
using NebulaLauncher.Core.Models;
using NebulaLauncher.Infrastructure.Windows.Persistence;

namespace NebulaLauncher.Tests;

public sealed class SqliteRecentApplicationsTests
{
    [Fact]
    public async Task ExistingSchemaOneSettingsDefaultToEmptyAndRetainUnknownDataWhenHistoryIsSaved()
    {
        var database = DatabasePath();
        var store = new SqliteLauncherStore(database);
        await store.InitializeAsync();
        const string legacyJson = """
            {"Hotkey":{"Modifiers":3,"VirtualKey":32,"FutureGesture":{"enabled":true}},
             "SceneShortcuts":{"Activate":{"Modifiers":0,"VirtualKey":13,"FutureActivate":"keep"},"FutureScene":{"value":17}},
             "MediaLibrary":[{"Id":"media:fixture","Name":"资料","Path":"D:\\Fixture","FutureFolder":{"value":"keep"}}],
             "MediaLibraryInitialized":true,
             "Sources":[{"Id":"source:fixture","Name":"来源","DirectoryPath":"D:\\Fixture","CategoryId":"other","FutureSource":42}],
             "ProxyConnection":{"Endpoint":"http://localhost:9098","ProtectedSecret":"fixture-ciphertext","FutureConnection":{"enabled":true}},
             "TransparencyPercent":37,"FutureSettings":{"nested":{"values":[1,2,3]}}}
            """;
        await WritePayloadAsync(database, legacyJson);
        var oldSettings = (await store.LoadSettingsAsync())!;
        Assert.Empty(oldSettings.RecentApplicationIds);
        var history = RecentApplicationsPolicy.RecordSuccessfulActivation(oldSettings.RecentApplicationIds, "missing:preserved");
        var updated = oldSettings with { RecentApplicationIds = history, Layout = oldSettings.Layout with { TopInset = 82, LeftInset = 60 } };
        await store.SaveSettingsAsync(updated);

        var restarted = new SqliteLauncherStore(database);
        await restarted.InitializeAsync();
        var restored = (await restarted.LoadSettingsAsync())!;
        Assert.Equal(new[] { "missing:preserved" }, restored.RecentApplicationIds);
        Assert.Equal(0, restored.Layout.TopInset);
        Assert.Equal(0, restored.Layout.LeftInset);
        Assert.Equal(37, restored.TransparencyPercent);
        Assert.Equal("http://localhost:9098", restored.ProxyConnection.Endpoint);
        Assert.Equal("fixture-ciphertext", restored.ProxyConnection.ProtectedSecret);
        Assert.True(restored.ProxyConnection.AdditionalData!["FutureConnection"].GetProperty("enabled").GetBoolean());
        Assert.Equal("keep", Assert.Single(restored.MediaLibrary).AdditionalData!["FutureFolder"].GetProperty("value").GetString());
        Assert.True(restored.MediaLibraryInitialized);
        Assert.Equal(42, Assert.Single(restored.Sources).AdditionalData!["FutureSource"].GetInt32());
        Assert.True(restored.Hotkey.AdditionalData!["FutureGesture"].GetProperty("enabled").GetBoolean());
        Assert.Equal("keep", restored.SceneShortcuts.Activate.AdditionalData!["FutureActivate"].GetString());
        Assert.Equal(17, restored.SceneShortcuts.AdditionalData!["FutureScene"].GetProperty("value").GetInt32());
        Assert.Equal(JsonSerializer.Serialize(oldSettings.AdditionalData!["FutureSettings"]), JsonSerializer.Serialize(restored.AdditionalData!["FutureSettings"]));
        Assert.Equal(JsonSerializer.Serialize(oldSettings.SceneShortcuts), JsonSerializer.Serialize(restored.SceneShortcuts));
        var payload = await ReadPayloadAsync(database);
        Assert.DoesNotContain("TopInset", payload);
        Assert.DoesNotContain("LeftInset", payload);
        Assert.Equal(1L, await SchemaVersionAsync(database));
    }

    [Fact]
    public async Task HistorySaveReloadDoesNotMutateCatalogOrHiddenApplicationCustomizations()
    {
        var database = DatabasePath();
        var store = new SqliteLauncherStore(database);
        await store.InitializeAsync();
        var catalog = new CatalogSnapshot([new("group", "分类", "#0099CC")],
            [new("visible", "可见", "group", "fixture", new(LaunchTargetKind.Executable, "unused")),
             new("hidden", "隐藏", "group", "fixture", new(LaunchTargetKind.Executable, "unused"))]);
        var customization = JsonSerializer.Deserialize<UserCustomization>("""
            {"ItemId":"hidden","Hidden":true,"CustomIconPath":"shortcuts/icons/custom/fixture.png",
             "NetworkRule":{"Kind":2,"Group":"工作","Selection":"节点","FutureRule":{"enabled":true}},
             "InputRule":{"ProfileId":"english","DisplayName":"English","FutureInput":42},
             "LaunchOptions":{"Arguments":"--fixture","WorkingDirectory":"D:\\Fixture","FutureLaunch":"keep"},
             "FutureItem":{"nested":"keep"}}
            """)!;
        await store.SaveCatalogAsync(catalog);
        await store.SaveCustomizationAsync(customization);
        var history = RecentApplicationsPolicy.RecordSuccessfulActivation(["hidden", "missing", "visible", "hidden"], "visible");
        await store.SaveSettingsAsync(new() { RecentApplicationIds = history });

        var restarted = new SqliteLauncherStore(database);
        var restoredSettings = (await restarted.LoadSettingsAsync())!;
        var restoredCatalog = await restarted.LoadCatalogAsync();
        var restoredCustomizations = await restarted.LoadCustomizationsAsync();
        Assert.Equal(new[] { "visible", "hidden", "missing" }, restoredSettings.RecentApplicationIds);
        Assert.Equal(JsonSerializer.Serialize(catalog), JsonSerializer.Serialize(restoredCatalog));
        Assert.Equal(JsonSerializer.Serialize(customization), JsonSerializer.Serialize(Assert.Single(restoredCustomizations)));
        var visible = CatalogProjector.Apply(restoredCatalog, restoredCustomizations);
        Assert.Equal("visible", Assert.Single(RecentApplicationsPolicy.Project(restoredSettings.RecentApplicationIds, visible)).Id);
        var unhidden = CatalogProjector.Apply(restoredCatalog, [customization with { Hidden = false }]);
        Assert.Equal(new[] { "visible", "hidden" }, RecentApplicationsPolicy.Project(restoredSettings.RecentApplicationIds, unhidden).Select(item => item.Id));
        await restarted.SaveSettingsAsync(restoredSettings with { RecentApplicationIds = [] });
        Assert.Empty((await store.LoadSettingsAsync())!.RecentApplicationIds);
        Assert.Equal(1L, await SchemaVersionAsync(database));
    }

    private static string DatabasePath()
    {
        var root = Environment.GetEnvironmentVariable("NEBULA_TEST_ROOT") ?? Path.Combine(AppContext.BaseDirectory, "test-data");
        var directory = Path.Combine(root, "recent-applications", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        return Path.Combine(directory, "launcher.db");
    }

    private static async Task WritePayloadAsync(string database, string payload)
    {
        using var connection = new SqliteConnection($"Data Source={database};Pooling=False");
        await connection.OpenAsync();
        using var command = connection.CreateCommand();
        command.CommandText = "INSERT INTO settings (id, payload) VALUES (1, $payload);";
        command.Parameters.AddWithValue("$payload", payload);
        await command.ExecuteNonQueryAsync();
    }

    private static async Task<object?> SchemaVersionAsync(string database)
    {
        using var connection = new SqliteConnection($"Data Source={database};Pooling=False");
        await connection.OpenAsync();
        using var command = connection.CreateCommand();
        command.CommandText = "PRAGMA user_version;";
        return await command.ExecuteScalarAsync();
    }

    private static async Task<string> ReadPayloadAsync(string database)
    {
        using var connection = new SqliteConnection($"Data Source={database};Pooling=False");
        await connection.OpenAsync();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT payload FROM settings WHERE id = 1;";
        return (string)(await command.ExecuteScalarAsync())!;
    }
}

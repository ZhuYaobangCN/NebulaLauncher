using System.Text.Json;
using Microsoft.Data.Sqlite;
using NebulaLauncher.App.ViewModels;
using NebulaLauncher.Application.Catalog;
using NebulaLauncher.Application.Contracts;
using NebulaLauncher.Core.Interaction;
using NebulaLauncher.Core.Layout;
using NebulaLauncher.Core.Models;
using NebulaLauncher.Infrastructure.Windows.Persistence;

namespace NebulaLauncher.Tests;

public sealed class ApplicationSizingTests
{
    [Fact]
    public async Task SchemaOneRetainsNestedUnknownSettingsAndUnrelatedFieldsWhenSavingSizes()
    {
        var root = Environment.GetEnvironmentVariable("NEBULA_TEST_ROOT") ?? Path.Combine(AppContext.BaseDirectory, "test-data");
        var path = Path.Combine(root, Guid.NewGuid().ToString("N"), "sizes.db");
        var store = new SqliteLauncherStore(path); await store.InitializeAsync();
        await using (var connection = new SqliteConnection($"Data Source={path}"))
        {
            await connection.OpenAsync(); using var command = connection.CreateCommand();
            command.CommandText = "INSERT INTO settings (id, payload) VALUES (1, $payload)";
            command.Parameters.AddWithValue("$payload", """
                {"Layout":{"ApplicationRadius":48,"Gap":23,"FutureLayout":{"value":"keep"}},
                 "TransparencyPercent":37,"CenterCursorOnOpen":false,"RecentApplicationIds":["alpha"],
                 "CustomWallpaperPath":"wallpapers/local.png","FutureSettings":{"value":42},
                 "ProxyConnection":{"Endpoint":"http://localhost:9098","ProtectedSecret":"fixture-ciphertext"}}
                """); await command.ExecuteNonQueryAsync();
        }
        var settings = (await store.LoadSettingsAsync())!;
        Assert.Equal(50, settings.Layout.ApplicationIconScalePercent);
        var model = Model(settings);
        model.SaveApplicationSizingAsync = async (diameter, iconScale) =>
        {
            var current = (await store.LoadSettingsAsync())!;
            await store.SaveSettingsAsync(current with { Layout = current.Layout with
                { ApplicationRadius = diameter / 2, ApplicationIconScalePercent = iconScale, TopInset = 99, LeftInset = 33 } });
        };
        await model.SetApplicationTileDiameterAsync(144); await model.SetApplicationIconScaleAsync(60);
        var restored = (await new SqliteLauncherStore(path).LoadSettingsAsync())!;
        Assert.Equal(72, restored.Layout.ApplicationRadius); Assert.Equal(60, restored.Layout.ApplicationIconScalePercent);
        Assert.Equal("keep", restored.Layout.AdditionalData!["FutureLayout"].GetProperty("value").GetString());
        Assert.Equal(42, restored.AdditionalData!["FutureSettings"].GetProperty("value").GetInt32());
        Assert.Equal(23, restored.Layout.Gap); Assert.Equal(37, restored.TransparencyPercent);
        Assert.False(restored.CenterCursorOnOpen); Assert.Equal("alpha", Assert.Single(restored.RecentApplicationIds));
        Assert.Equal("wallpapers/local.png", restored.CustomWallpaperPath);
        Assert.Equal("fixture-ciphertext", restored.ProxyConnection.ProtectedSecret);
        Assert.Equal(0, restored.Layout.TopInset); Assert.Equal(0, restored.Layout.LeftInset);
        await using var checkConnection = new SqliteConnection($"Data Source={path}"); await checkConnection.OpenAsync();
        using var version = checkConnection.CreateCommand(); version.CommandText = "PRAGMA user_version";
        Assert.Equal(1L, await version.ExecuteScalarAsync());
    }

    [Fact]
    public async Task SliderRequestsCoalesceBothFieldsAndFailureRestoresLastSuccessfulPreview()
    {
        var model = Model(); var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        List<(double Diameter, double Scale)> saved = [];
        model.SaveApplicationSizingAsync = async (diameter, scale) => { saved.Add((diameter, scale)); if (saved.Count == 1) await gate.Task; };
        var first = model.SetApplicationTileDiameterAsync(110);
        var middle = model.SetApplicationIconScaleAsync(60);
        var last = model.SetApplicationTileDiameterAsync(144);
        Assert.Equal(144, model.ApplicationTileDiameter); Assert.Equal(60, model.ApplicationIconScalePercent);
        var flush = model.FlushAppearanceAsync(); Assert.False(flush.IsCompleted);
        gate.SetResult(); await Task.WhenAll(first, middle, last, flush);
        Assert.Equal(new[] { (110d, 50d), (144d, 60d) }, saved);
        Assert.Equal(72, model.Settings.Layout.ApplicationRadius); Assert.Equal(60, model.Settings.Layout.ApplicationIconScalePercent);
        model.SaveApplicationSizingAsync = (_, _) => throw new IOException("fixture write failure");
        await model.SetApplicationTileDiameterAsync(64);
        Assert.Equal(144, model.ApplicationTileDiameter); Assert.Equal(60, model.ApplicationIconScalePercent);
        Assert.Contains("未保存", model.Status);
        model.SaveApplicationSizingAsync = (_, _) => Task.CompletedTask; await model.ResetApplicationSizingAsync();
        Assert.Equal(96, model.ApplicationTileDiameter); Assert.Equal(50, model.ApplicationIconScalePercent);
    }

    [Theory]
    [InlineData(64)]
    [InlineData(96)]
    [InlineData(144)]
    public async Task ExpandedSearchAndRecentApplicationsKeepTheSameDiameterWithoutChangingSavedCoordinates(double diameter)
    {
        UserCustomization[] saved = [new(LayoutCustomizations.CategoryKey("group"), Position: new(.18, .4)),
            new(LayoutCustomizations.ApplicationKey("group", "alpha"), Position: new(2, 1))];
        var model = Model(customizations: saved); model.Open(); model.SetViewport(new(1600, 1000));
        var original = model.Tiles.Single().Placement;
        model.SaveLayoutAsync = _ => throw new InvalidOperationException("Size adjustment must not write manual positions.");
        model.Expand("group"); model.OpenSettings();
        await model.SetApplicationTileDiameterAsync(diameter);
        Assert.True(model.IsSettingsOpen); Assert.Equal(LauncherStage.Category, model.Session.Stage);
        Assert.Equal(diameter, model.RecentTileDiameter);
        Assert.All(model.Tiles.Where(tile => !tile.IsCategory), tile => Assert.Equal(diameter, tile.Placement.Radius * 2));
        var label = model.Tiles.Single(tile => tile.IsCategory);
        Assert.Equal(original.Center, label.Placement.Center); Assert.True(label.Placement.Radius < original.Radius);
        Assert.Equal(new LayoutPoint(2, 1), EditableLayout.ToCell(model.Tiles.Single(tile => tile.Id == "alpha").Placement.Center,
            label.Placement.Center, model.Settings.Layout));
        Assert.False(model.CanUndoLayout);
        model.SetViewport(new(640, 384));
        Assert.True(model.IsSettingsOpen); Assert.Equal(LauncherStage.Category, model.Session.Stage);
        Assert.Equal("group", model.Session.ActiveCategoryId);
        Assert.All(model.Tiles.Where(tile => !tile.IsCategory), tile => Assert.Equal(diameter, tile.Placement.Radius * 2));
        model.SetViewport(new(1600, 1000));
        Assert.Equal(original.Center, model.Tiles.Single(tile => tile.IsCategory).Placement.Center);
        Assert.Equal(new LayoutPoint(2, 1), EditableLayout.ToCell(model.Tiles.Single(tile => tile.Id == "alpha").Placement.Center,
            model.ExpansionAnchor!.Value, model.Settings.Layout));
        model.CloseSettings(); model.Back(); Assert.True(model.SearchInitial('A'));
        Assert.Equal(diameter, model.Tiles.Single().Placement.Radius * 2);
        model.OpenSettings(); await model.SetApplicationIconScaleAsync(60); model.CloseSettings();
        Assert.True(model.SearchInitial('A')); Assert.Equal(LauncherStage.Search, model.Session.Stage);
        Assert.Equal("alpha", model.KeyboardTileId);
        model.Back(); Assert.Equal(original.Center, model.Tiles.Single().Placement.Center);
        model.Expand("group");
        Assert.Equal(new LayoutPoint(2, 1), EditableLayout.ToCell(model.Tiles.Single(tile => tile.Id == "alpha").Placement.Center,
            model.ExpansionAnchor!.Value, model.Settings.Layout));
    }

    [Fact]
    public async Task InvalidInputCannotPersistNonFiniteSizesAndExistingPayloadsKeepDefaults()
    {
        var legacy = JsonSerializer.Deserialize<LauncherSettings>("{}")!;
        Assert.Equal(48, legacy.Layout.ApplicationRadius); Assert.Equal(50, legacy.Layout.ApplicationIconScalePercent);
        var model = Model(); await model.SetApplicationTileDiameterAsync(double.NaN); await model.SetApplicationIconScaleAsync(double.PositiveInfinity);
        Assert.Equal(96, model.ApplicationTileDiameter); Assert.Equal(50, model.ApplicationIconScalePercent);
        await model.SetApplicationTileDiameterAsync(900); Assert.Equal(144, model.ApplicationTileDiameter);
        await model.SetApplicationIconScaleAsync(-1); Assert.Equal(35, model.ApplicationIconScalePercent);
        Assert.Throws<ArgumentOutOfRangeException>(() => new LauncherSettings { Layout = new() { ApplicationIconScalePercent = 100 } }.Validate());
    }

    [Theory]
    [InlineData(1920, 912, 6)]
    [InlineData(1600, 832, 6)]
    [InlineData(1280, 632, 4)]
    [InlineData(1280, 632, 9)]
    public async Task IncreasingApplicationTilesKeepsOverviewCategorySizesAndPositionsIndependent(int width, int height, int count)
    {
        var categories = Enumerable.Range(0, count).Select(index => new Category($"group:{index}", $"分类 {index}", "#87CBB7")).ToArray();
        var items = categories.Select(category => new LauncherItem($"app:{category.Id}", "Alpha", category.Id, "fixture",
            new(LaunchTargetKind.Shortcut, "unused"))).ToArray();
        var model = new MainViewModel(new(categories, items), new(), new HoneycombLayoutEngine(), new NoLaunch(), true);
        model.Open(); model.SetViewport(new(width, height)); model.OpenSettings();
        var placements = model.Tiles.Select(tile => tile.Placement).ToArray();
        model.SaveLayoutAsync = _ => throw new InvalidOperationException("Application size changes must not rewrite category positions.");
        foreach (var diameter in new[] { 64d, 96d, 144d })
        {
            await model.SetApplicationTileDiameterAsync(diameter);
            Assert.Equal(LauncherStage.Overview, model.Session.Stage);
            Assert.Equal(count, model.Tiles.Count);
            Assert.Equal(placements, model.Tiles.Select(tile => tile.Placement));
            Assert.Equal(diameter, model.RecentTileDiameter);
        }
        await model.SetApplicationIconScaleAsync(60);
        Assert.Equal(placements, model.Tiles.Select(tile => tile.Placement));
        Assert.False(model.CanUndoLayout);
    }

    [Theory]
    [InlineData(640, 384, 4)]
    [InlineData(800, 504, 9)]
    public void CompactOverviewReclaimsTheActualRecentRowSpaceToKeepCategoriesUsable(int width, int height, int count)
    {
        var categories = Enumerable.Range(0, count).Select(index => new Category($"custom:{index}", $"分类 {index}", "#87CBB7")).ToArray();
        var model = new MainViewModel(new(categories, []), new(), new HoneycombLayoutEngine(), new NoLaunch(), true);
        model.Open(); model.SetViewport(new(width, height));
        Assert.All(model.Tiles, tile => Assert.True(tile.Placement.Radius >= 24));
        Assert.Equal(104, model.RecentTopInset);
        Assert.Equal(96, model.RecentTileDiameter);
        model.Expand(categories[0].Id);
        Assert.Equal(LauncherStage.Category, model.Session.Stage);
    }

    [Fact]
    public async Task StableOverviewReservationDoesNotRejectSavedCategoriesInTheUnusedRecentRowSpace()
    {
        var saved = new[] { new UserCustomization(LayoutCustomizations.CategoryKey("group"), Position: new(.2, .25)) };
        var model = Model(customizations: saved); model.Open(); model.SetViewport(new(1280, 1000));
        var position = new LayoutPoint(256, 250);
        Assert.Equal(position, model.Tiles.Single().Placement.Center);
        Assert.True(position.Y - model.Tiles.Single().Placement.Radius - model.Settings.Layout.Padding >= model.RecentTopInset);
        Assert.True(position.Y - model.Tiles.Single().Placement.Radius - model.Settings.Layout.Padding < 152);
        model.SaveLayoutAsync = _ => throw new InvalidOperationException("Appearance preview must not change saved category coordinates.");
        await model.SetApplicationTileDiameterAsync(64);
        Assert.Equal(position, model.Tiles.Single().Placement.Center);
        await model.SetApplicationTileDiameterAsync(96);
        Assert.Equal(position, model.Tiles.Single().Placement.Center);
        Assert.False(model.CanUndoLayout);
    }

    private static MainViewModel Model(LauncherSettings? settings = null, IReadOnlyList<UserCustomization>? customizations = null) => new(
        new([new("group", "分类", "#87CBB7")], [new("alpha", "Alpha", "group", "fixture", new(LaunchTargetKind.Shortcut, "unused"))]),
        settings ?? new() { RecentApplicationIds = ["alpha"] }, new HoneycombLayoutEngine(), new NoLaunch(), true, customizations);
    private sealed class NoLaunch : IApplicationLauncher { public void Launch(LauncherItem item) => throw new InvalidOperationException("Size checks must not launch applications."); }
}

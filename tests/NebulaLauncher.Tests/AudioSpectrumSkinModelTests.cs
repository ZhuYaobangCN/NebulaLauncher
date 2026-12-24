using System.Text.Json;
using NebulaLauncher.Application.Widgets;
using NebulaLauncher.Core.Models;

namespace NebulaLauncher.Tests;

public sealed class AudioSpectrumSkinModelTests
{
    [Fact]
    public void CatalogUsesStableImmutableBuiltInIdentitiesAndFallsBackWithoutEditingTheRecord()
    {
        Assert.Equal(new[] { "silver-silk", "classic-bars" }, AudioSpectrumSkins.All.Select(skin => skin.Id));
        Assert.Equal(new[] { "银白丝线", "经典细柱" }, AudioSpectrumSkins.All.Select(skin => skin.Name));
        Assert.Throws<NotSupportedException>(() => ((IList<AudioSpectrumSkinDefinition>)AudioSpectrumSkins.All)[0] = new("other", "Other"));
        Assert.True(AudioSpectrumSkins.IsKnown(AudioSpectrumSkins.SilverSilk));
        Assert.False(AudioSpectrumSkins.IsKnown("SILVER-SILK"));
        var item = new DesktopWidget { Kind = DesktopWidgetKind.AudioSpectrum, AudioSpectrumSkinId = "future-skin" };
        Assert.Equal(AudioSpectrumSkins.SilverSilk, AudioSpectrumSkins.GetEffective(item.AudioSpectrumSkinId).Id);
        Assert.Equal("future-skin", item.AudioSpectrumSkinId);
        Assert.Equal(AudioSpectrumSkins.ClassicBars, AudioSpectrumSkins.GetEffective(AudioSpectrumSkins.ClassicBars).Id);
    }

    [Fact]
    public void OlderSettingsWithoutTheFieldAndNewModulesUseSilverSilkWithoutSchemaChanges()
    {
        var saved = JsonSerializer.Deserialize<LauncherSettings>("""{"Widgets":[{"Id":"old","Kind":3,"Title":"频谱"}]}""")!;
        Assert.Equal(AudioSpectrumSkins.SilverSilk, saved.Widgets.Single().AudioSpectrumSkinId);
        Assert.Equal(AudioSpectrumSkins.SilverSilk, new DesktopWidget().AudioSpectrumSkinId);
    }

    [Theory]
    [InlineData("classic-bars")]
    [InlineData("future-skin-v9")]
    [InlineData("")]
    [InlineData(null)]
    public async Task KnownAndUnknownSavedChoicesSurviveOtherEditsAndJsonRoundTrip(string? skin)
    {
        var original = Item() with { AudioSpectrumSkinId = skin, AdditionalData = Extension("futureWidget", "{\"keep\":true}") };
        IReadOnlyList<DesktopWidget>? persisted = null;
        var controller = new DesktopWidgetController([original], items => { persisted = items; return Task.CompletedTask; }, new Engine());
        Assert.True(await controller.UpdateAsync(original with { Title = "新名称" }));
        Assert.True(await controller.MoveAsync(original.Id, -400, 320));
        Assert.True(await controller.ResizeAsync(original.Id, 1.75));
        Assert.True(await controller.SetVisibleAsync(original.Id, false));
        Assert.True(await controller.SetVisibleAsync(original.Id, true));
        var reloaded = JsonSerializer.Deserialize<DesktopWidget>(JsonSerializer.Serialize(persisted!.Single()))!;
        Assert.Equal(skin, reloaded.AudioSpectrumSkinId);
        Assert.Equal("新名称", reloaded.Title);
        Assert.Equal(-400, reloaded.Left); Assert.Equal(320, reloaded.Top); Assert.Equal(1.75, reloaded.Scale);
        Assert.True(reloaded.IsVisible); Assert.True(reloaded.AdditionalData!["futureWidget"].GetProperty("keep").GetBoolean());
    }

    [Fact]
    public async Task ExplicitKnownSkinChangePreservesGeometryTimerStateUnknownDataAndSiblingItems()
    {
        var original = Item() with { AdditionalData = Extension("futureWidget", "[1,2]") };
        var deadline = DateTimeOffset.Parse("2026-11-01T12:00:00Z");
        var timer = new DesktopWidget { Id = "timer", Kind = DesktopWidgetKind.Timer, Title = "计时", EndsAtUtc = deadline };
        var saves = 0;
        var controller = new DesktopWidgetController([original, timer], _ => { saves++; return Task.CompletedTask; }, new Engine());
        Assert.True(await controller.UpdateAsync(original with
        {
            AudioSpectrumSkinId = AudioSpectrumSkins.ClassicBars, Left = 999, Top = 999, Scale = .65,
            IsVisible = false, EndsAtUtc = deadline, TargetDate = new(2030, 1, 1), AdditionalData = null
        }));
        Assert.Equal(original with { AudioSpectrumSkinId = AudioSpectrumSkins.ClassicBars }, controller.ModuleItem(original.Kind));
        Assert.Equal(timer, controller.Items.Single(item => item.Id == timer.Id)); Assert.Equal(1, saves);
        Assert.True(await controller.UpdateAsync(controller.ModuleItem(original.Kind)! with { AudioSpectrumSkinId = AudioSpectrumSkins.SilverSilk }));
        Assert.Equal(AudioSpectrumSkins.SilverSilk, controller.ModuleItem(original.Kind)!.AudioSpectrumSkinId);
    }

    [Theory]
    [InlineData("not-installed")]
    [InlineData(null)]
    [InlineData("")]
    public async Task ANewUnknownSelectionIsRejectedWithoutLosingThePreviousChoice(string? invalid)
    {
        var original = Item(); var saves = 0;
        var controller = new DesktopWidgetController([original], _ => { saves++; return Task.CompletedTask; }, new Engine());
        Assert.False(await controller.UpdateAsync(original with { AudioSpectrumSkinId = invalid, Title = "不会保存" }));
        Assert.Equal(original, controller.ModuleItem(original.Kind)); Assert.Equal(0, saves);
        Assert.Contains("皮肤", controller.Error);
    }

    [Fact]
    public async Task SkinSaveFailureKeepsTheCommittedChoiceAndUnknownMetadata()
    {
        var original = Item() with { AudioSpectrumSkinId = "future-kept", AdditionalData = Extension("future", "true") };
        var controller = new DesktopWidgetController([original], _ => throw new IOException("fixture skin save failed"), new Engine());
        Assert.False(await controller.UpdateAsync(original with { AudioSpectrumSkinId = AudioSpectrumSkins.SilverSilk }));
        Assert.Equal(original, controller.ModuleItem(original.Kind)); Assert.Contains("fixture", controller.Error);
    }

    [Theory]
    [InlineData(DesktopWidgetKind.Timer)]
    [InlineData(DesktopWidgetKind.Date)]
    [InlineData(DesktopWidgetKind.SystemStatus)]
    public async Task OtherWidgetKindsIgnoreSkinFieldsInAnEditorDraft(DesktopWidgetKind kind)
    {
        var original = Item() with { Kind = kind, AudioSpectrumSkinId = "future-nonspectrum", TargetDate = new(2026, 12, 1) };
        var controller = new DesktopWidgetController([original], _ => Task.CompletedTask, new Engine());
        Assert.True(await controller.UpdateAsync(original with { Title = "改名", AudioSpectrumSkinId = AudioSpectrumSkins.ClassicBars }));
        Assert.Equal("future-nonspectrum", controller.ModuleItem(kind)!.AudioSpectrumSkinId);
        Assert.Equal("改名", controller.ModuleItem(kind)!.Title);
    }

    [Fact]
    public async Task FirstEnableUsesTheSameDefaultAsLegacyRecordsAndReenableRetainsTheSelection()
    {
        var controller = new DesktopWidgetController([], _ => Task.CompletedTask, new Engine());
        Assert.True(await controller.SetKindEnabledAsync(DesktopWidgetKind.AudioSpectrum, true));
        var item = controller.ModuleItem(DesktopWidgetKind.AudioSpectrum)!;
        Assert.Equal(AudioSpectrumSkins.SilverSilk, item.AudioSpectrumSkinId);
        Assert.True(await controller.UpdateAsync(item with { AudioSpectrumSkinId = AudioSpectrumSkins.ClassicBars }));
        Assert.True(await controller.SetKindEnabledAsync(item.Kind, false));
        Assert.True(await controller.SetKindEnabledAsync(item.Kind, true));
        Assert.Equal(AudioSpectrumSkins.ClassicBars, controller.ModuleItem(item.Kind)!.AudioSpectrumSkinId);
        Assert.Equal(item.Id, controller.ModuleItem(item.Kind)!.Id);
    }

    private static DesktopWidget Item() => new()
    { Id = "spectrum", Kind = DesktopWidgetKind.AudioSpectrum, Title = "频谱", Left = -300, Top = 120, Scale = 1.25 };
    private static Dictionary<string, JsonElement> Extension(string key, string json) => new()
    { [key] = JsonDocument.Parse(json).RootElement.Clone() };
    private sealed class Engine : IWidgetScriptEngine
    {
        public WidgetDisplay Render(DesktopWidget widget, DateTimeOffset now, DateOnly today) => new("", "", 0, false);
        public DesktopWidget Apply(DesktopWidget widget, string action, DateTimeOffset now) => widget;
    }
}

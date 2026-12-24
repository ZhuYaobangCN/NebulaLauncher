using System.Text.Json;
using NebulaLauncher.Application.Widgets;
using NebulaLauncher.Core.Models;
using NebulaLauncher.Infrastructure.Windows.Widgets;

namespace NebulaLauncher.Tests;

public sealed class AudioSpectrumModelTests
{
    private const int Rate = 48_000;

    [Fact]
    public void SilenceAndDcAreZeroAndDoNotRetainAnEarlierAudioWindow()
    {
        var processor = new AudioSpectrumProcessor();
        var tone = Analyze(processor, Tone(1500));
        Assert.True(tone.Max() > .99);
        var silence = Analyze(processor, new float[AudioSpectrumProcessor.WindowSize]);
        Assert.All(silence, level => Assert.Equal(0, level));
        Assert.All(Analyze(processor, Enumerable.Repeat(.8f, AudioSpectrumProcessor.WindowSize).ToArray()), level => Assert.Equal(0, level));
        Assert.True(tone.Max() > .99); // Prior published frames are independent of reused FFT scratch.
    }

    [Fact]
    public void CalibratedSineAmplitudeAndVolumeChangesRemainVisibleWithoutAutomaticGain()
    {
        var processor = new AudioSpectrumProcessor();
        var full = Analyze(processor, Tone(1500)); var half = Analyze(processor, Tone(1500, .5));
        Assert.InRange(full.Max(), .99999, 1);
        Assert.InRange(half.Max(), .49999, .50001);
        Assert.Equal(Array.IndexOf(full.ToArray(), full.Max()), Array.IndexOf(half.ToArray(), half.Max()));
    }

    [Theory]
    [InlineData(93.75)]
    [InlineData(375)]
    [InlineData(1500)]
    [InlineData(6000)]
    [InlineData(12000)]
    public void MeasuredTonesPeakInTheirLogarithmicFrequencyBand(double frequency)
    {
        var result = Analyze(new(), Tone(frequency));
        var expected = Math.Clamp((int)(Math.Log(frequency / 40) / Math.Log(16_000d / 40) * AudioSpectrumProcessor.BandCount), 0, 31);
        Assert.Equal(expected, Array.IndexOf(result.ToArray(), result.Max()));
        Assert.InRange(result.Max(), .99, 1);
        Assert.InRange(result.Count(level => level > .01), 1, 3);
    }

    [Fact]
    public void LatestWindowIsAnalyzedOnceWithoutAccumulatingOverlappingSnapshotSamples()
    {
        var processor = new AudioSpectrumProcessor(); var latest = Tone(6000);
        var prefixed = Tone(375).Concat(latest).ToArray();
        var expected = Analyze(processor, latest);
        Assert.Equal(expected, Analyze(processor, prefixed));
        Assert.Equal(expected, Analyze(processor, prefixed));
        Assert.Equal(expected, processor.Analyze((ReadOnlySpan<float>)latest, Rate));
    }

    [Fact]
    public void ShortInvalidAndClippedSamplesNeverProduceInvalidLevels()
    {
        var processor = new AudioSpectrumProcessor();
        Assert.All(Analyze(processor, []), level => Assert.Equal(0, level));
        var values = Analyze(processor, [float.NaN, float.PositiveInfinity, -3, 3, .25f]);
        Assert.Equal(32, values.Count);
        Assert.All(values, level => Assert.True(double.IsFinite(level) && level is >= 0 and <= 1));
        Assert.Throws<ArgumentOutOfRangeException>(() => processor.Analyze((IReadOnlyList<float>)[], 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => processor.Analyze((IReadOnlyList<float>)[], 768_000));
    }

    [Theory]
    [InlineData(8000, 1000)]
    [InlineData(44100, 1378.125)]
    [InlineData(96000, 3000)]
    [InlineData(192000, 6000)]
    public void EndpointMixSampleRatesUseTheirOwnFrequencyScale(int sampleRate, double frequency)
    {
        var result = new AudioSpectrumProcessor().Analyze((IReadOnlyList<float>)Tone(frequency, sampleRate: sampleRate), sampleRate);
        var maximum = Math.Min(16000, sampleRate / 2d);
        var expected = Math.Clamp((int)(Math.Log(frequency / 40) / Math.Log(maximum / 40) * 32), 0, 31);
        Assert.Equal(expected, Array.IndexOf(result.ToArray(), result.Max()));
        Assert.InRange(result.Max(), .99, 1);
    }

    [Fact]
    public void LuaUsesRealAmplitudesSilenceAndBoundedTimeBasedAttackRelease()
    {
        var engine = new LuaWidgetScriptEngine();
        var silence = engine.RenderSpectrum(Levels(0), [], .033);
        Assert.True(silence.IsSilent); Assert.All(silence.Bars, value => Assert.Equal(0, value));
        var rising = engine.RenderSpectrum(Levels(1), silence.Bars, .033);
        Assert.False(rising.IsSilent); Assert.All(rising.Bars, value => Assert.InRange(value, .6, .62));
        var held = engine.RenderSpectrum(Levels(1), rising.Bars, .033);
        Assert.All(held.Bars, value => Assert.InRange(value, .84, .86));
        var falling = engine.RenderSpectrum(Levels(0), rising.Bars, .033);
        Assert.True(falling.IsSilent); Assert.True(falling.Bars[0] > rising.Bars[0] / 2);
        var previous = falling.Bars;
        for (var index = 0; index < 20; index++) previous = engine.RenderSpectrum(Levels(0), previous, .25).Bars;
        Assert.All(previous, value => Assert.Equal(0, value));
        Assert.All(engine.RenderSpectrum(Levels(1), [], 0).Bars, value => Assert.Equal(0, value));
        Assert.All(engine.RenderSpectrum(Levels(1e-5), [], .25).Bars, value => Assert.Equal(0, value));
    }

    [Fact]
    public void LuaNormalizesNonfiniteHostValuesAndRejectsMalformedScriptOutput()
    {
        var levels = Levels(1).ToArray(); levels[0] = double.NaN; levels[1] = -1; levels[2] = double.PositiveInfinity;
        var display = new LuaWidgetScriptEngine().RenderSpectrum(levels, [], .25);
        Assert.Equal(0, display.Bars[0]); Assert.Equal(0, display.Bars[1]); Assert.Equal(0, display.Bars[2]);
        Assert.All(display.Bars, value => Assert.True(double.IsFinite(value) && value is >= 0 and <= 1));
        Assert.Throws<ArgumentException>(() => new LuaWidgetScriptEngine().RenderSpectrum([1], [], .1));
        var malformed = new LuaWidgetScriptEngine(new Dictionary<DesktopWidgetKind, string>
        { [DesktopWidgetKind.AudioSpectrum] = "return { render=function() return {bars={2},silent=false} end }" });
        Assert.Throws<InvalidDataException>(() => malformed.RenderSpectrum(Levels(1), [], .1));
        var endless = new LuaWidgetScriptEngine(new Dictionary<DesktopWidgetKind, string>
        { [DesktopWidgetKind.AudioSpectrum] = "return { render=function() while true do end end }" });
        Assert.Throws<InvalidDataException>(() => endless.RenderSpectrum(Levels(1), [], .1));
    }

    [Fact]
    public async Task SpectrumModuleUsesDesktopLayerAndTogglePreservesIdentityGeometryAndOtherWidgets()
    {
        var timer = new DesktopWidget { Id = "timer", Kind = DesktopWidgetKind.Timer, EndsAtUtc = DateTimeOffset.UtcNow.AddMinutes(5) };
        var controller = new DesktopWidgetController([timer], _ => Task.CompletedTask, new LuaWidgetScriptEngine());
        Assert.True(await controller.SetKindEnabledAsync(DesktopWidgetKind.AudioSpectrum, true));
        var item = controller.ModuleItem(DesktopWidgetKind.AudioSpectrum)!;
        Assert.Equal("音频频谱", item.Title); Assert.Null(item.EndsAtUtc);
        Assert.Equal(new WidgetWindowPresentation(WidgetWindowLayer.Desktop, false, false), WidgetWindowPolicy.ForKind(item.Kind));
        Assert.True(await controller.MoveAsync(item.Id, -350, 240));
        Assert.True(await controller.ResizeAsync(item.Id, 1.5));
        Assert.True(await controller.SetKindEnabledAsync(item.Kind, false));
        Assert.True(await controller.SetKindEnabledAsync(item.Kind, true));
        var restored = controller.ModuleItem(item.Kind)!;
        Assert.Equal(item.Id, restored.Id); Assert.Equal(-350, restored.Left); Assert.Equal(240, restored.Top); Assert.Equal(1.5, restored.Scale);
        Assert.Equal(timer, controller.Items.Single(widget => widget.Id == timer.Id));
        Assert.False(await controller.StartAsync(item.Id));
        Assert.Equal(0, (int)DesktopWidgetKind.Timer); Assert.Equal(1, (int)DesktopWidgetKind.Date);
        Assert.Equal(2, (int)DesktopWidgetKind.SystemStatus); Assert.Equal(3, (int)DesktopWidgetKind.AudioSpectrum);
    }

    [Fact]
    public void OptionalSpectrumKeyRoundTripsAndPreservesUnknownSettingsAndUnlockReservation()
    {
        var settings = JsonSerializer.Deserialize<LauncherSettings>("""{"future":{"retained":true},"ScreenLockEnabled":false}""")!;
        Assert.Null(settings.AudioSpectrumWidgetHotkey);
        var key = new HotkeyGesture(HotkeyModifiers.Control | HotkeyModifiers.Alt, 0x7A);
        var assigned = ShortcutConfiguration.From(settings) with { AudioSpectrumWidget = key };
        assigned.Validate(); var saved = assigned.Patch(settings);
        var roundTrip = JsonSerializer.Deserialize<LauncherSettings>(JsonSerializer.Serialize(saved))!;
        Assert.Equal(key, roundTrip.AudioSpectrumWidgetHotkey);
        Assert.True(roundTrip.AdditionalData!["future"].GetProperty("retained").GetBoolean());
        Assert.False(roundTrip.ScreenLockEnabled);
        Assert.Throws<ArgumentException>(() => (assigned with { TimerWidget = key }).Validate());
        Assert.Throws<ArgumentException>(() => (assigned with { AudioSpectrumWidget = assigned.ScreenLock, ScreenLockHotkeyEnabled = false }).Validate());
        Assert.Null((assigned with { AudioSpectrumWidget = null }).Patch(roundTrip).AudioSpectrumWidgetHotkey);
    }

    private static IReadOnlyList<double> Analyze(AudioSpectrumProcessor processor, float[] samples) => processor.Analyze((IReadOnlyList<float>)samples, Rate);
    private static IReadOnlyList<double> Levels(double value) => Enumerable.Repeat(value, 32).ToArray();
    private static float[] Tone(double frequency, double amplitude = 1, int sampleRate = Rate) => Enumerable.Range(0, AudioSpectrumProcessor.WindowSize)
        .Select(index => (float)(amplitude * Math.Sin(2 * Math.PI * frequency * index / sampleRate))).ToArray();
}

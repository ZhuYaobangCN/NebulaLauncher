using System.Text.Json;
using NebulaLauncher.Core.Models;
using NebulaLauncher.Infrastructure.Windows.Widgets;

namespace NebulaLauncher.Tests;

public sealed class LuaWidgetScriptTests
{
    private static readonly DateTimeOffset Now = new(2026, 10, 24, 12, 0, 0, TimeSpan.Zero);
    private static DesktopWidget Timer(int seconds = 90) => new()
    { Id = "test", Kind = DesktopWidgetKind.Timer, Title = "倒计时", DurationSeconds = seconds, RemainingSeconds = seconds };

    [Fact]
    public void PackagedTimerCountsAcrossSleepAndRestartsWithoutTickWrites()
    {
        var engine = new LuaWidgetScriptEngine();
        var running = engine.Apply(Timer(), "start", Now);
        Assert.Equal(Now.AddSeconds(90), running.EndsAtUtc);
        Assert.Equal("00:01:00", engine.Render(running, Now.AddSeconds(30), new(2026, 10, 24)).Value);
        var restored = JsonSerializer.Deserialize<DesktopWidget>(JsonSerializer.Serialize(running))!;
        var finished = new LuaWidgetScriptEngine().Render(restored, Now.AddDays(2), new(2026, 10, 26));
        Assert.Equal("00:00:00", finished.Value);
        Assert.Equal("时间到", finished.Caption);
        Assert.True(finished.IsComplete);
        Assert.Equal(1, finished.Progress);
    }

    [Fact]
    public void PackagedTimerPauseResumeResetPreservesIdentityAndCeilingRemainder()
    {
        var engine = new LuaWidgetScriptEngine();
        var running = engine.Apply(Timer(), "start", Now);
        var paused = engine.Apply(running, "pause", Now.AddMilliseconds(30_001));
        Assert.Equal(60, paused.RemainingSeconds);
        Assert.Null(paused.EndsAtUtc);
        Assert.Equal("00:01:00", engine.Render(paused, Now.AddHours(1), new(2026, 10, 24)).Value);
        var resumed = engine.Apply(paused, "start", Now.AddHours(1));
        Assert.Equal(Now.AddHours(1).AddSeconds(60), resumed.EndsAtUtc);
        var reset = engine.Apply(resumed, "reset", Now.AddHours(1));
        Assert.Equal(90, reset.RemainingSeconds);
        Assert.Null(reset.EndsAtUtc);
        Assert.Equal("test", reset.Id);
    }

    [Fact]
    public void RepeatedStartDoesNotExtendARunningDeadlineAndFinishedStartRestarts()
    {
        var engine = new LuaWidgetScriptEngine();
        var running = engine.Apply(Timer(1), "start", Now);
        Assert.Equal(running, engine.Apply(running, "start", Now.AddMilliseconds(500)));
        Assert.Equal(Now.AddSeconds(3), engine.Apply(running, "start", Now.AddSeconds(2)).EndsAtUtc);
    }

    [Theory]
    [InlineData(0, "今天", true)]
    [InlineData(1, "1 天", false)]
    [InlineData(-5, "5 天", true)]
    public void DateScriptUsesCalendarDayNumbers(int delta, string text, bool complete)
    {
        var today = new DateOnly(2028, 2, 28);
        var widget = Timer() with { Kind = DesktopWidgetKind.Date, TargetDate = today.AddDays(delta) };
        var display = new LuaWidgetScriptEngine().Render(widget, Now, today);
        Assert.Equal(text, display.Value);
        Assert.Equal(complete, display.IsComplete);
        if (delta < 0) Assert.StartsWith("已过去", display.Caption);
    }

    [Fact]
    public void LeapDayAndDaylightSavingDoNotChangeDateMath()
    {
        var engine = new LuaWidgetScriptEngine();
        var widget = Timer() with { Kind = DesktopWidgetKind.Date, TargetDate = new(2028, 3, 1) };
        Assert.Equal("2 天", engine.Render(widget, Now, new(2028, 2, 28)).Value);
        Assert.Equal("1 天", engine.Render(widget, Now.AddHours(23), new(2028, 2, 29)).Value);
    }

    [Fact]
    public void SandboxDoesNotExposeSystemApisOrHostObjects()
    {
        var engine = Custom("""
            assert(io == nil and os == nil and require == nil and dofile == nil and loadfile == nil)
            assert(load == nil and luanet == nil and clr == nil and debug == nil and dynamic == nil)
            assert(print == nil and collectgarbage == nil and coroutine == nil)
            return { render = function(state, clock)
                assert(state.GetType == nil and clock.GetType == nil)
                return { value = "OK", caption = "", progress = 0, complete = false }
            end }
            """);
        Assert.Equal("OK", engine.Render(Timer(), Now, new(2026, 10, 24)).Value);
    }

    [Theory]
    [InlineData("while true do end")]
    [InlineData("return { render = function() while true do end end }")]
    public void InstructionBudgetStopsInfiniteInitializationOrRendering(string code)
    {
        var engine = Custom(code);
        Assert.Throws<InvalidDataException>(() => engine.Render(Timer(), Now, new(2026, 10, 24)));
    }

    [Fact]
    public void InstructionBudgetAlsoStopsUnboundedActions()
    {
        var engine = Custom("""
            return {
                render = function() return { value = "OK", caption = "", progress = 0, complete = false } end,
                apply = function() while true do end end
            }
            """);
        Assert.Throws<InvalidDataException>(() => engine.Apply(Timer(), "start", Now));
        Assert.Equal("OK", engine.Render(Timer(), Now, new(2026, 10, 24)).Value);
    }

    [Theory]
    [InlineData("{ remaining = -1 }")]
    [InlineData("{ remaining = 91 }")]
    [InlineData("{ remaining = 1.5 }")]
    [InlineData("{ remaining = 0/0 }")]
    [InlineData("{ remaining = 90, ends_at_ms = 0 }")]
    [InlineData("{ remaining = 90, ends_at_ms = 1/0 }")]
    public void InvalidActionResultsCannotEnterPersistedState(string result)
    {
        var engine = Custom("return { render = function() end, apply = function() return " + result + " end }");
        var original = Timer();
        Assert.Throws<InvalidDataException>(() => engine.Apply(original, "start", Now));
        Assert.Null(original.EndsAtUtc);
        Assert.Equal(90, original.RemainingSeconds);
    }

    [Fact]
    public void ApplyingLuaActionsPreservesHostOwnedFields()
    {
        var original = Timer() with
        {
            Left = 42, Top = -80, IsVisible = false,
            AdditionalData = new() { ["future"] = JsonSerializer.SerializeToElement("preserved") }
        };
        var running = new LuaWidgetScriptEngine().Apply(original, "start", Now);
        Assert.Equal(original, running with { EndsAtUtc = original.EndsAtUtc });
        Assert.Equal("preserved", running.AdditionalData!["future"].GetString());
    }

    [Theory]
    [InlineData("{ value = 'x', caption = '', progress = 0/0, complete = false }")]
    [InlineData("{ value = 'x', caption = '', progress = 2, complete = false }")]
    [InlineData("{ value = 3, caption = '', progress = 0, complete = false }")]
    [InlineData("{ value = string.rep('x', 81), caption = '', progress = 0, complete = false }")]
    [InlineData("{ value = 'x', caption = '', progress = 0, complete = 'false' }")]
    public void ScriptOutputsAreValidated(string value)
    {
        Assert.Throws<InvalidDataException>(() => Custom("return { render = function() return " + value + " end }")
            .Render(Timer(), Now, new(2026, 10, 24)));
    }

    [Fact]
    public void UnknownKindAndActionsAreRejectedWithoutMutatingState()
    {
        var engine = new LuaWidgetScriptEngine();
        Assert.Throws<InvalidDataException>(() => engine.Render(Timer() with { Kind = (DesktopWidgetKind)99 }, Now, new(2026, 10, 24)));
        Assert.Throws<ArgumentException>(() => engine.Apply(Timer(), "open", Now));
    }

    private static LuaWidgetScriptEngine Custom(string code) => new(new Dictionary<DesktopWidgetKind, string> { [DesktopWidgetKind.Timer] = code });
}

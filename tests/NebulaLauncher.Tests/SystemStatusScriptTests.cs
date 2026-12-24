using System.Globalization;
using NebulaLauncher.Application.Widgets;
using NebulaLauncher.Core.Models;
using NebulaLauncher.Infrastructure.Windows.Widgets;

namespace NebulaLauncher.Tests;

public sealed class SystemStatusScriptTests
{
    [Fact]
    public void LuaFormatsFourMetricsAndPhysicalMemoryDetail()
    {
        var result = new LuaWidgetScriptEngine().RenderSystemStatus(new(24.4, 8UL << 30, 32UL << 30, 2560, 5.5 * (1 << 20)));
        Assert.Equal("24%", result.Cpu);
        Assert.Equal("25%", result.Memory);
        Assert.Equal("8.0 / 32.0 GiB", result.MemoryDetail);
        Assert.Equal("2.5 KiB/s", result.Upload);
        Assert.Equal("5.5 MiB/s", result.Download);
        Assert.Equal(0.244, result.CpuProgress);
        Assert.Equal(0.25, result.MemoryProgress);
    }

    [Fact]
    public void UnknownIsDistinctFromMeasuredZero()
    {
        var engine = new LuaWidgetScriptEngine();
        var unknown = engine.RenderSystemStatus(SystemStatusSnapshot.Empty);
        Assert.Equal(new("—", "—", "—", "—", "—", 0, 0), unknown);
        var zero = engine.RenderSystemStatus(new(0, 0, 1UL << 30, 0, 0));
        Assert.Equal("0%", zero.Cpu); Assert.Equal("0%", zero.Memory);
        Assert.Equal("0 B/s", zero.Upload); Assert.Equal("0 B/s", zero.Download);
    }

    [Theory]
    [InlineData(1, "1 B/s")]
    [InlineData(1023, "1023 B/s")]
    [InlineData(1024, "1.0 KiB/s")]
    [InlineData(1048576, "1.0 MiB/s")]
    [InlineData(1073741824, "1.0 GiB/s")]
    public void RateUnitsUseBytesAndBinaryMultiples(double rate, string expected)
    {
        var result = new LuaWidgetScriptEngine().RenderSystemStatus(SystemStatusSnapshot.Empty with { UploadBytesPerSecond = rate });
        Assert.Equal(expected, result.Upload);
        Assert.Equal("—", result.Download);
    }

    [Fact]
    public void InvalidHostValuesCannotContaminateOtherMetrics()
    {
        var result = new LuaWidgetScriptEngine().RenderSystemStatus(new(double.NaN, 101, 100, -1, 1024));
        Assert.Equal("—", result.Cpu); Assert.Equal("—", result.Memory);
        Assert.Equal("—", result.MemoryDetail); Assert.Equal("—", result.Upload);
        Assert.Equal("1.0 KiB/s", result.Download);
        Assert.Equal(0, result.CpuProgress); Assert.Equal(0, result.MemoryProgress);
    }

    [Theory]
    [InlineData(double.PositiveInfinity)]
    [InlineData(double.NegativeInfinity)]
    [InlineData(double.NaN)]
    [InlineData(1e300)]
    public void NonFiniteAndUnboundedRatesAreUnavailable(double rate)
    {
        var result = new LuaWidgetScriptEngine().RenderSystemStatus(SystemStatusSnapshot.Empty with { DownloadBytesPerSecond = rate });
        Assert.Equal("—", result.Download);
    }

    [Fact]
    public void FormattingDoesNotDependOnWindowsDecimalSeparator()
    {
        var previous = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("de-DE");
            Assert.Equal("2.5 KiB/s", new LuaWidgetScriptEngine().RenderSystemStatus(
                SystemStatusSnapshot.Empty with { UploadBytesPerSecond = 2560 }).Upload);
        }
        finally { CultureInfo.CurrentCulture = previous; }
    }

    [Fact]
    public void StatusScriptReceivesOnlyPrimitiveMetricsInExistingSandbox()
    {
        var engine = Custom("""
            assert(io == nil and os == nil and require == nil and load == nil and luanet == nil)
            return { render = function(state)
                assert(state.GetType == nil and state.cpu == 25 and state.memory_used == 1024)
                assert(state.upload == nil and state.download == 0)
                return { cpu = "OK", memory = "", memory_detail = "", upload = "", download = "",
                    cpu_progress = 0, memory_progress = 0 }
            end }
            """);
        Assert.Equal("OK", engine.RenderSystemStatus(new(25, 1024, 2048, null, 0)).Cpu);
    }

    [Theory]
    [InlineData("while true do end")]
    [InlineData("return { render = function() while true do end end }")]
    public void StatusScriptCannotExceedInstructionBudget(string script) =>
        Assert.Throws<InvalidDataException>(() => Custom(script).RenderSystemStatus(SystemStatusSnapshot.Empty));

    [Theory]
    [InlineData("cpu = string.rep('x', 41), cpu_progress = 0")]
    [InlineData("cpu = 'x', cpu_progress = 0/0")]
    [InlineData("cpu = 'x', cpu_progress = 2")]
    [InlineData("cpu = 25, cpu_progress = 0")]
    [InlineData("cpu = 'bad\\ntext', cpu_progress = 0")]
    public void StatusResultsRemainBoundedAndValidated(string fields) =>
        Assert.Throws<InvalidDataException>(() => Custom("return { render = function() return { " + fields +
            ", memory = '', memory_detail = '', upload = '', download = '', memory_progress = 0 } end }")
            .RenderSystemStatus(SystemStatusSnapshot.Empty));

    private static LuaWidgetScriptEngine Custom(string script) =>
        new(new Dictionary<DesktopWidgetKind, string> { [DesktopWidgetKind.SystemStatus] = script });

    [Theory]
    [InlineData(1024, "1.0 KiB/s")]
    [InlineData(65_536, "64.0 KiB/s")]
    [InlineData(1_048_576, "1.0 MiB/s")]
    [InlineData(1_152_921_504_606_846_976d, "1.0 EiB/s")]
    public void LuaFormatsSharedNetworkHistoryScale(double maximum, string expected) =>
        Assert.Equal(expected, new LuaWidgetScriptEngine().RenderNetworkScale(maximum));

    [Theory]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    [InlineData(-1)]
    [InlineData(1e300)]
    public void InvalidNetworkScaleIsUnknown(double maximum) =>
        Assert.Equal("—", new LuaWidgetScriptEngine().RenderNetworkScale(maximum));

    [Theory]
    [InlineData("while true do end")]
    [InlineData("return string.rep('x', 41)")]
    [InlineData("return 'bad\\ntext'")]
    [InlineData("return 25")]
    public void NetworkScaleProjectionKeepsTheScriptBudgetAndOutputValidation(string body) =>
        Assert.Throws<InvalidDataException>(() => Custom("return { render = function() return {} end, network_scale = function(value) " + body + " end }")
            .RenderNetworkScale(1024));
}

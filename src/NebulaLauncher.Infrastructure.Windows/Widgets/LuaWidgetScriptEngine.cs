using System.Globalization;
using MoonSharp.Interpreter;
using NebulaLauncher.Application.Widgets;
using NebulaLauncher.Core.Models;

namespace NebulaLauncher.Infrastructure.Windows.Widgets;

/// <summary>Runs packaged Lua widget modules against primitive state only. External skins are not loaded.</summary>
public sealed class LuaWidgetScriptEngine : IWidgetScriptEngine, ISystemStatusScriptEngine, IAudioSpectrumScriptEngine, IAiUsageScriptEngine
{
    private const int InstructionBudget = 20_000;
    private readonly object _gate = new();
    private readonly IReadOnlyDictionary<DesktopWidgetKind, string> _sources;
    private readonly Dictionary<DesktopWidgetKind, Module> _modules = [];
    private sealed record Module(Script Script, Table Exports);

    public LuaWidgetScriptEngine() : this(new Dictionary<DesktopWidgetKind, string>
    {
        [DesktopWidgetKind.Timer] = ReadPackaged("timer.lua"),
        [DesktopWidgetKind.Date] = ReadPackaged("date.lua"),
        [DesktopWidgetKind.SystemStatus] = ReadPackaged("system-status.lua"),
        [DesktopWidgetKind.AudioSpectrum] = ReadPackaged("audio-spectrum.lua"),
        [DesktopWidgetKind.AiUsage] = ReadPackaged("ai-usage.lua")
    }) { }

    // Tests can prove the restrictions without exposing runtime script installation.
    internal LuaWidgetScriptEngine(IReadOnlyDictionary<DesktopWidgetKind, string> sources) => _sources = sources;

    public AudioSpectrumDisplay RenderSpectrum(IReadOnlyList<double> magnitudes, IReadOnlyList<double> previousBars, double elapsedSeconds)
    {
        ArgumentNullException.ThrowIfNull(magnitudes); ArgumentNullException.ThrowIfNull(previousBars);
        if (magnitudes.Count != AudioSpectrumProcessor.BandCount || previousBars.Count is not (0 or AudioSpectrumProcessor.BandCount))
            throw new ArgumentException("音频频谱的数据数量无效。");
        lock (_gate)
        {
            var module = GetModule(DesktopWidgetKind.AudioSpectrum);
            var state = new Table(module.Script); var values = new Table(module.Script); var previous = new Table(module.Script);
            for (var index = 0; index < AudioSpectrumProcessor.BandCount; index++)
            {
                values.Set(index + 1, DynValue.NewNumber(double.IsFinite(magnitudes[index]) ? Math.Clamp(magnitudes[index], 0, 1) : 0));
                var value = previousBars.Count == 0 ? 0 : previousBars[index];
                previous.Set(index + 1, DynValue.NewNumber(double.IsFinite(value) ? Math.Clamp(value, 0, 1) : 0));
            }
            state.Set("magnitudes", DynValue.NewTable(values)); state.Set("previous", DynValue.NewTable(previous));
            state.Set("elapsed", DynValue.NewNumber(double.IsFinite(elapsedSeconds) ? Math.Clamp(elapsedSeconds, 0, .25) : 0));
            var result = RequireTable(Run(module.Script, module.Exports.Get("render"), DynValue.NewTable(state)));
            var bars = RequireTable(result.Get("bars")); var silent = result.Get("silent");
            if (bars.Length != AudioSpectrumProcessor.BandCount || silent.Type != DataType.Boolean)
                throw new InvalidDataException("音频频谱的显示内容无效。");
            var levels = new double[AudioSpectrumProcessor.BandCount];
            for (var index = 0; index < levels.Length; index++)
            {
                levels[index] = RequireNumber(bars.Get(index + 1));
                if (levels[index] is < 0 or > 1) throw new InvalidDataException("音频频谱的显示高度无效。");
            }
            return new(Array.AsReadOnly(levels), silent.Boolean);
        }
    }

    public AiUsageDisplay RenderAiUsage(AiUsageSnapshot snapshot, DateTimeOffset nowUtc)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        lock (_gate)
        {
            var module = GetModule(DesktopWidgetKind.AiUsage);
            var state = new Table(module.Script);
            static string StateName(AiProviderState value) => value switch
            {
                AiProviderState.Disabled => "disabled",
                AiProviderState.Unconfigured => "unconfigured",
                AiProviderState.Available => "available",
                _ => "error"
            };
            static DynValue OptionalFraction(double? value) => value is { } number && double.IsFinite(number) && number is >= 0 and <= 1
                ? DynValue.NewNumber(number) : DynValue.Nil;
            static DynValue OptionalResetSeconds(DateTimeOffset? resetUtc, DateTimeOffset now) => resetUtc is { } target
                ? DynValue.NewNumber(Math.Max(0, (target - now).TotalSeconds)) : DynValue.Nil;
            static DynValue OptionalNonNegative(double? value) => value is { } number && double.IsFinite(number) && number >= 0
                ? DynValue.NewNumber(number) : DynValue.Nil;
            static DynValue OptionalMoney(decimal? value) => value is { } amount && amount is >= -1_000_000_000m and <= 1_000_000_000m
                ? DynValue.NewNumber((double)amount) : DynValue.Nil;
            static DynValue OptionalText(string? value, int maximum)
            {
                if (string.IsNullOrWhiteSpace(value)) return DynValue.Nil;
                var clean = new string(value.Trim().Select(ch => char.IsControl(ch) ? ' ' : ch).ToArray()).Trim();
                if (clean.Length == 0) return DynValue.Nil;
                return DynValue.NewString(clean.Length <= maximum ? clean : clean[..maximum]);
            }

            var gemini = snapshot.Gemini;
            state.Set("gemini_state", DynValue.NewString(StateName(gemini.State)));
            state.Set("gemini_plan", OptionalText(gemini.Plan, 48));
            state.Set("gemini_short", OptionalFraction(gemini.ShortWindowRemainingFraction));
            state.Set("gemini_short_reset_s", OptionalResetSeconds(gemini.ShortWindowResetUtc, nowUtc));
            state.Set("gemini_weekly", OptionalFraction(gemini.WeeklyRemainingFraction));
            state.Set("gemini_weekly_reset_s", OptionalResetSeconds(gemini.WeeklyResetUtc, nowUtc));
            state.Set("gemini_credits", OptionalNonNegative(gemini.CreditsBalance));
            state.Set("gemini_error", OptionalText(gemini.Error, 120));

            var deepSeek = snapshot.DeepSeek;
            state.Set("deepseek_state", DynValue.NewString(StateName(deepSeek.State)));
            state.Set("deepseek_available", deepSeek.IsAvailable is { } available ? DynValue.NewBoolean(available) : DynValue.Nil);
            state.Set("deepseek_currency", OptionalText(deepSeek.Currency, 12));
            state.Set("deepseek_total", OptionalMoney(deepSeek.TotalBalance));
            state.Set("deepseek_granted", OptionalMoney(deepSeek.GrantedBalance));
            state.Set("deepseek_topped_up", OptionalMoney(deepSeek.ToppedUpBalance));
            state.Set("deepseek_error", OptionalText(deepSeek.Error, 120));

            var ageSeconds = snapshot.UpdatedUtc is { } updated ? Math.Max(0, (nowUtc - updated).TotalSeconds) : (double?)null;
            state.Set("updated_age_s", OptionalNonNegative(ageSeconds));

            var table = RequireTable(Run(module.Script, module.Exports.Get("render"), DynValue.NewTable(state)));
            var progress = RequireNumber(table.Get("gemini_progress"));
            if (progress is < 0 or > 1) throw new InvalidDataException("AI 额度进度无效。");
            var geminiWarning = table.Get("gemini_warning");
            var deepSeekWarning = table.Get("deepseek_warning");
            if (geminiWarning.Type != DataType.Boolean || deepSeekWarning.Type != DataType.Boolean)
                throw new InvalidDataException("AI 额度状态标记无效。");
            return new(
                RequireText(table.Get("gemini_primary"), 48),
                RequireText(table.Get("gemini_secondary"), 140),
                RequireText(table.Get("gemini_reset"), 40),
                progress,
                geminiWarning.Boolean,
                RequireText(table.Get("deepseek_primary"), 48),
                RequireText(table.Get("deepseek_detail"), 140),
                RequireText(table.Get("deepseek_status"), 24),
                deepSeekWarning.Boolean,
                RequireText(table.Get("updated"), 40));
        }
    }

    public SystemStatusDisplay RenderSystemStatus(SystemStatusSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        lock (_gate)
        {
            var module = GetModule(DesktopWidgetKind.SystemStatus);
            var state = new Table(module.Script);
            static DynValue Number(double? value, double maximum) => value is { } number &&
                double.IsFinite(number) && number >= 0 && number <= maximum ? DynValue.NewNumber(number) : DynValue.Nil;
            state.Set("cpu", Number(snapshot.CpuPercent, 100));
            var validMemory = snapshot.MemoryTotalBytes is > 0 && snapshot.MemoryUsedBytes is { } used && used <= snapshot.MemoryTotalBytes;
            state.Set("memory_used", validMemory ? DynValue.NewNumber(snapshot.MemoryUsedBytes!.Value) : DynValue.Nil);
            state.Set("memory_total", validMemory ? DynValue.NewNumber(snapshot.MemoryTotalBytes!.Value) : DynValue.Nil);
            state.Set("upload", Number(snapshot.UploadBytesPerSecond, 1e18));
            state.Set("download", Number(snapshot.DownloadBytesPerSecond, 1e18));
            var table = RequireTable(Run(module.Script, module.Exports.Get("render"), DynValue.NewTable(state)));
            var cpuProgress = RequireNumber(table.Get("cpu_progress"));
            var memoryProgress = RequireNumber(table.Get("memory_progress"));
            if (cpuProgress is < 0 or > 1 || memoryProgress is < 0 or > 1)
                throw new InvalidDataException("系统状态进度无效。");
            return new(RequireText(table.Get("cpu"), 40), RequireText(table.Get("memory"), 40),
                RequireText(table.Get("memory_detail"), 80), RequireText(table.Get("upload"), 40),
                RequireText(table.Get("download"), 40), cpuProgress, memoryProgress);
        }
    }

    public string RenderNetworkScale(double bytesPerSecond)
    {
        lock (_gate)
        {
            var module = GetModule(DesktopWidgetKind.SystemStatus);
            var rate = double.IsFinite(bytesPerSecond) && bytesPerSecond is >= 0 and <= 1_152_921_504_606_846_976d
                ? DynValue.NewNumber(bytesPerSecond) : DynValue.Nil;
            return RequireText(Run(module.Script, module.Exports.Get("network_scale"), rate), 40);
        }
    }

    public WidgetDisplay Render(DesktopWidget widget, DateTimeOffset now, DateOnly today)
    {
        lock (_gate)
        {
            var module = GetModule(widget.Kind);
            var result = Run(module.Script, module.Exports.Get("render"), State(module.Script, widget), Clock(module.Script, now, today));
            var table = RequireTable(result);
            var progress = RequireNumber(table.Get("progress"));
            if (progress is < 0 or > 1) throw new InvalidDataException("小组件进度无效。");
            var complete = table.Get("complete");
            if (complete.Type != DataType.Boolean) throw new InvalidDataException("小组件完成状态无效。");
            return new(RequireText(table.Get("value"), 80), RequireText(table.Get("caption"), 160), progress, complete.Boolean);
        }
    }

    public DesktopWidget Apply(DesktopWidget widget, string action, DateTimeOffset now)
    {
        if (widget.Kind != DesktopWidgetKind.Timer || action is not ("start" or "pause" or "reset"))
            throw new ArgumentException("该小组件不支持此操作。");
        lock (_gate)
        {
            var module = GetModule(widget.Kind);
            var result = Run(module.Script, module.Exports.Get("apply"), State(module.Script, widget),
                Clock(module.Script, now, DateOnly.FromDateTime(now.DateTime)), DynValue.NewString(action));
            var table = RequireTable(result);
            var remaining = RequireNumber(table.Get("remaining"));
            if (remaining < 0 || remaining > widget.DurationSeconds || remaining != Math.Truncate(remaining))
                throw new InvalidDataException("小组件剩余时长无效。");
            var end = table.Get("ends_at_ms");
            DateTimeOffset? deadline = null;
            if (!end.IsNil())
            {
                var milliseconds = RequireNumber(end);
                if (milliseconds < DateTimeOffset.MinValue.ToUnixTimeMilliseconds() || milliseconds > DateTimeOffset.MaxValue.ToUnixTimeMilliseconds())
                    throw new InvalidDataException("小组件结束时间无效。");
                deadline = DateTimeOffset.FromUnixTimeMilliseconds(checked((long)milliseconds));
                if (deadline < now || deadline > now.AddSeconds(widget.DurationSeconds))
                    throw new InvalidDataException("小组件结束时间超出范围。");
            }
            return widget with { RemainingSeconds = (int)remaining, EndsAtUtc = deadline };
        }
    }

    private Module GetModule(DesktopWidgetKind kind)
    {
        if (_modules.TryGetValue(kind, out var existing)) return existing;
        if (!_sources.TryGetValue(kind, out var source) || source.Length > 32_768)
            throw new InvalidDataException("无法加载此小组件。");
        var script = new Script(CoreModules.Basic | CoreModules.Math | CoreModules.String | CoreModules.Table);
        // No registered CLR types, host callbacks, load/require, io, os, dynamic, debugger or coroutine globals.
        script.Globals.Set("print", DynValue.Nil);
        script.Globals.Set("collectgarbage", DynValue.Nil);
        var exports = RequireTable(Run(script, script.LoadString(source, null, "nebula-widget-" + kind)));
        if (exports.Get("render").Type != DataType.Function) throw new InvalidDataException("小组件缺少显示方法。");
        var module = new Module(script, exports);
        _modules.Add(kind, module);
        return module;
    }

    private static DynValue Run(Script script, DynValue function, params DynValue[] arguments)
    {
        if (function.Type != DataType.Function) throw new InvalidDataException("小组件方法无效。");
        var coroutine = script.CreateCoroutine(function).Coroutine;
        coroutine.AutoYieldCounter = InstructionBudget;
        var result = coroutine.Resume(arguments);
        if (coroutine.State != CoroutineState.Dead || result.Type == DataType.YieldRequest)
            throw new InvalidDataException("小组件执行超过限制。");
        return result;
    }

    private static DynValue State(Script script, DesktopWidget widget)
    {
        if (widget.DurationSeconds is < 1 or > DesktopWidgetController.MaximumDurationSeconds ||
            widget.RemainingSeconds < 0 || widget.RemainingSeconds > widget.DurationSeconds)
            throw new InvalidDataException("小组件计时配置无效。");
        if (widget.Kind == DesktopWidgetKind.Date && widget.TargetDate is null)
            throw new InvalidDataException("小组件未设置日期。");
        var state = new Table(script);
        state.Set("duration", DynValue.NewNumber(widget.DurationSeconds));
        state.Set("remaining", DynValue.NewNumber(widget.RemainingSeconds));
        state.Set("ends_at_ms", widget.EndsAtUtc is { } end ? DynValue.NewNumber(end.ToUnixTimeMilliseconds()) : DynValue.Nil);
        state.Set("target_day", widget.TargetDate is { } date ? DynValue.NewNumber(date.DayNumber) : DynValue.Nil);
        state.Set("target_label", DynValue.NewString(widget.TargetDate?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) ?? ""));
        return DynValue.NewTable(state);
    }

    private static DynValue Clock(Script script, DateTimeOffset now, DateOnly today)
    {
        var clock = new Table(script);
        clock.Set("now_ms", DynValue.NewNumber(now.ToUnixTimeMilliseconds()));
        clock.Set("today_day", DynValue.NewNumber(today.DayNumber));
        return DynValue.NewTable(clock);
    }

    private static Table RequireTable(DynValue value) => value.Type == DataType.Table
        ? value.Table : throw new InvalidDataException("小组件返回内容无效。");

    private static double RequireNumber(DynValue value) => value.Type == DataType.Number && double.IsFinite(value.Number)
        ? value.Number : throw new InvalidDataException("小组件返回数字无效。");

    private static string RequireText(DynValue value, int maximum) => value.Type == DataType.String && value.String.Length <= maximum &&
        !value.String.Any(char.IsControl) ? value.String : throw new InvalidDataException("小组件返回文字无效。");

    private static string ReadPackaged(string fileName)
    {
        using var stream = typeof(LuaWidgetScriptEngine).Assembly.GetManifestResourceStream(
            "NebulaLauncher.Infrastructure.Windows.Widgets.Scripts." + fileName) ?? throw new InvalidDataException("内置小组件脚本缺失。");
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }
}

using NebulaLauncher.Core.Models;

namespace NebulaLauncher.Application.Widgets;

/// <summary>Serializes widget mutations and exposes only successfully persisted state.</summary>
public sealed class DesktopWidgetController
{
    public const int MaximumWidgets = 20;
    public const int MaximumDurationSeconds = 7 * 24 * 60 * 60;
    public const double MinimumScale = 0.65;
    public const double MaximumScale = 2;
    private readonly Func<IReadOnlyList<DesktopWidget>, Task> _save;
    private readonly IWidgetScriptEngine _engine;
    private readonly TimeProvider _time;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly object _pendingGate = new();
    private readonly object _moduleGate = new();
    private readonly Dictionary<DesktopWidgetKind, string> _moduleIds = [];
    private TaskCompletionSource _idle = CompletedSource();
    private int _pending;

    public DesktopWidgetController(IReadOnlyList<DesktopWidget> items,
        Func<IReadOnlyList<DesktopWidget>, Task> save, IWidgetScriptEngine engine,
        TimeProvider? timeProvider = null)
    {
        ArgumentNullException.ThrowIfNull(items);
        ArgumentNullException.ThrowIfNull(save);
        ArgumentNullException.ThrowIfNull(engine);
        Items = Array.AsReadOnly(items.ToArray());
        _save = save;
        _engine = engine;
        _time = timeProvider ?? TimeProvider.System;
        foreach (var kind in Enum.GetValues<DesktopWidgetKind>()) _ = ModuleItem(kind);
    }

    public IReadOnlyList<DesktopWidget> Items { get; private set; }
    public bool IsSaving => Volatile.Read(ref _pending) != 0;
    public string? Error { get; private set; }
    public event EventHandler? Changed;

    /// <summary>Returns the single configured instance for a built-in module; older extra records remain stored.</summary>
    public DesktopWidget? ModuleItem(DesktopWidgetKind kind) => FindModuleItem(Items, kind);

    public Task<bool> SetKindEnabledAsync(DesktopWidgetKind kind, bool enabled) => MutateAsync(items =>
    {
        if (!Enum.IsDefined(kind)) throw new ArgumentException("不支持的小组件类型。");
        var item = FindModuleItem(items, kind);
        if (item is null)
        {
            if (!enabled) return null;
            var created = new DesktopWidget
            {
                Id = "widget:" + Guid.NewGuid().ToString("N"), Kind = kind,
                Title = kind switch
                {
                    DesktopWidgetKind.Timer => "倒计时",
                    DesktopWidgetKind.Date => "目标日期",
                    DesktopWidgetKind.SystemStatus => "系统状态",
                    DesktopWidgetKind.AudioSpectrum => "音频频谱",
                    DesktopWidgetKind.AiUsage => "AI 额度",
                    _ => throw new ArgumentException("不支持的小组件类型。")
                },
                TargetDate = kind == DesktopWidgetKind.Date ? DateOnly.FromDateTime(_time.GetLocalNow().DateTime).AddDays(30) : null,
                AiUsage = kind == DesktopWidgetKind.AiUsage ? new AiUsageWidgetSettings() : null
            };
            Validate(created);
            return [.. items, created];
        }
        var next = items.Select(existing => existing is not null && existing.Kind == kind
            ? existing with { IsVisible = existing.Id == item.Id && enabled } : existing!).ToArray();
        var normalized = NormalizeModules(next);
        return normalized.SequenceEqual(items) ? null : normalized;
    });

    public WidgetDisplay Render(DesktopWidget widget)
    {
        try
        {
            return _engine.Render(widget, _time.GetUtcNow(), DateOnly.FromDateTime(_time.GetLocalNow().DateTime));
        }
        catch (Exception exception)
        {
            // Rendering can run every second; do not recursively raise Changed on script failure.
            Error = $"小组件显示失败：{exception.Message}";
            return new WidgetDisplay("—", "暂时无法显示", 0, false);
        }
    }

    public Task<bool> AddAsync(DesktopWidgetKind kind, string title, int durationSeconds, DateOnly? targetDate) =>
        MutateAsync(items =>
        {
            if (items.Count >= MaximumWidgets) throw new ArgumentException($"最多可添加 {MaximumWidgets} 个小组件。");
            if (!Enum.IsDefined(kind)) throw new ArgumentException("不支持的小组件类型。");
            var item = new DesktopWidget
            {
                Id = "widget:" + Guid.NewGuid().ToString("N"), Kind = kind,
                Title = NormalizeTitle(title), DurationSeconds = durationSeconds,
                RemainingSeconds = durationSeconds, TargetDate = targetDate
            };
            Validate(item);
            if (kind == DesktopWidgetKind.Timer)
            {
                var started = _engine.Apply(item, "start", _time.GetUtcNow());
                item = item with { RemainingSeconds = started.RemainingSeconds, EndsAtUtc = started.EndsAtUtc };
                Validate(item);
            }
            return [.. items, item];
        });

    /// <summary>Edits presentation/configuration only; concurrent timer, visibility and move operations survive.</summary>
    public Task<bool> UpdateAsync(DesktopWidget widget) => MutateItemAsync(widget.Id, current =>
    {
        if (widget.Kind != current.Kind || !Enum.IsDefined(current.Kind))
            throw new ArgumentException("不能更改已有小组件的类型。");
        if (current.Kind == DesktopWidgetKind.AudioSpectrum &&
            !string.Equals(widget.AudioSpectrumSkinId, current.AudioSpectrumSkinId, StringComparison.Ordinal) &&
            !AudioSpectrumSkins.IsKnown(widget.AudioSpectrumSkinId))
            throw new ArgumentException("请选择可用的频谱皮肤。");
        var durationChanged = current.Kind == DesktopWidgetKind.Timer && widget.DurationSeconds != current.DurationSeconds;
        return current with
        {
            Title = NormalizeTitle(widget.Title),
            DurationSeconds = current.Kind == DesktopWidgetKind.Timer ? widget.DurationSeconds : current.DurationSeconds,
            RemainingSeconds = durationChanged ? widget.DurationSeconds : current.RemainingSeconds,
            EndsAtUtc = durationChanged ? null : current.EndsAtUtc,
            TargetDate = current.Kind == DesktopWidgetKind.Date ? widget.TargetDate : current.TargetDate,
            AudioSpectrumSkinId = current.Kind == DesktopWidgetKind.AudioSpectrum ? widget.AudioSpectrumSkinId : current.AudioSpectrumSkinId,
            AiUsage = current.Kind == DesktopWidgetKind.AiUsage ? (widget.AiUsage ?? current.AiUsage ?? new AiUsageWidgetSettings()) : current.AiUsage
        };
    });

    public Task<bool> RemoveAsync(string id) => MutateAsync(items =>
        items.Any(item => item.Id == id) ? items.Where(item => item.Id != id).ToArray() : null);

    public Task<bool> SetVisibleAsync(string id, bool visible) =>
        MutateItemAsync(id, item => item with { IsVisible = visible }, validateKnown: false);

    public Task<bool> MoveAsync(string id, double left, double top) => MutateItemAsync(id, item =>
    {
        if (!double.IsFinite(left) || !double.IsFinite(top)) throw new ArgumentException("小组件位置无效。");
        return item with { Left = left, Top = top };
    }, validateKnown: false);

    public Task<bool> ResizeAsync(string id, double scale) => MutateItemAsync(id, item =>
    {
        if (!double.IsFinite(scale) || scale is < MinimumScale or > MaximumScale)
            throw new ArgumentException("小组件尺寸超出可调整范围。");
        return item with { Scale = scale };
    }, validateKnown: false);

    public Task<bool> StartAsync(string id) => ApplyAsync(id, "start");
    public Task<bool> PauseAsync(string id) => ApplyAsync(id, "pause");
    public Task<bool> ResetAsync(string id) => ApplyAsync(id, "reset");

    public Task FlushAsync()
    {
        lock (_pendingGate) return _idle.Task;
    }

    public static int Remaining(DesktopWidget widget, DateTimeOffset now)
    {
        var maximum = Math.Clamp(widget.DurationSeconds, 1, MaximumDurationSeconds);
        return widget.EndsAtUtc is { } end
            ? (int)Math.Clamp(Math.Ceiling((end - now).TotalSeconds), 0, maximum)
            : Math.Clamp(widget.RemainingSeconds, 0, maximum);
    }

    public static int DaysRemaining(DesktopWidget widget, DateOnly today) =>
        widget.TargetDate is { } date ? date.DayNumber - today.DayNumber : 0;

    private Task<bool> ApplyAsync(string id, string action) => MutateItemAsync(id, current =>
    {
        if (current.Kind != DesktopWidgetKind.Timer) throw new ArgumentException("该小组件不支持计时操作。");
        var result = _engine.Apply(current, action, _time.GetUtcNow());
        return current with { RemainingSeconds = result.RemainingSeconds, EndsAtUtc = result.EndsAtUtc };
    });

    private Task<bool> MutateItemAsync(string id, Func<DesktopWidget, DesktopWidget> mutate, bool validateKnown = true) =>
        MutateAsync(items =>
        {
            var index = -1;
            for (var i = 0; i < items.Count; i++) if (items[i].Id == id) { index = i; break; }
            if (index < 0) return null;
            var updated = mutate(items[index]);
            if (validateKnown) Validate(updated);
            if (updated == items[index]) return null;
            var next = items.ToArray();
            next[index] = updated;
            return next;
        });

    private async Task<bool> MutateAsync(Func<IReadOnlyList<DesktopWidget>, IReadOnlyList<DesktopWidget>?> mutate)
    {
        lock (_pendingGate)
        {
            if (_pending++ == 0) _idle = new(TaskCreationOptions.RunContinuationsAsynchronously);
        }
        NotifyChanged();
        await _gate.WaitAsync();
        try
        {
            Error = null;
            var next = mutate(Items);
            if (next is null) return false;
            // Copy before persistence so a save callback cannot replace or reorder the published collection.
            var snapshot = Array.AsReadOnly(NormalizeModules(next).ToArray());
            await _save(snapshot);
            Items = snapshot;
            return true;
        }
        catch (Exception exception)
        {
            Error = $"小组件未保存：{exception.Message}";
            return false;
        }
        finally
        {
            _gate.Release();
            lock (_pendingGate)
            {
                if (--_pending == 0) _idle.TrySetResult();
            }
            NotifyChanged();
        }
    }

    private void NotifyChanged()
    {
        // View failures must not cancel a committed save, strand the pending queue, or
        // prevent the remaining views from observing the same state transition.
        if (Changed is not { } changed) return;
        foreach (EventHandler subscriber in changed.GetInvocationList())
        {
            try { subscriber(this, EventArgs.Empty); }
            catch (Exception exception) { Error ??= $"小组件界面更新失败：{exception.Message}"; }
        }
    }

    private DesktopWidget? FindModuleItem(IReadOnlyList<DesktopWidget> items, DesktopWidgetKind kind)
    {
        if (!Enum.IsDefined(kind)) return null;
        lock (_moduleGate)
        {
            if (_moduleIds.TryGetValue(kind, out var id) && items.FirstOrDefault(item => item is not null && item.Kind == kind && item.Id == id) is { } pinned)
                return pinned;
            var candidates = items.Where(item => item is not null && item.Kind == kind && !string.IsNullOrWhiteSpace(item.Id));
            var chosen = candidates.FirstOrDefault(item => item.IsVisible) ?? candidates.FirstOrDefault();
            // Only pin committed records. A failed first enable must not publish an unpersisted identity.
            if (chosen is not null && ReferenceEquals(items, Items)) _moduleIds[kind] = chosen.Id;
            return chosen;
        }
    }

    private IReadOnlyList<DesktopWidget> NormalizeModules(IReadOnlyList<DesktopWidget> items)
    {
        var result = items.ToList();
        foreach (var kind in Enum.GetValues<DesktopWidgetKind>())
        {
            var chosen = FindModuleItem(items, kind);
            if (chosen is null) continue;
            var firstIndex = result.FindIndex(item => item is not null && item.Kind == kind);
            var selectedIndex = result.FindIndex(item => ReferenceEquals(item, chosen));
            // Pin the chosen legacy configuration through restart, including after disabling it.
            if (selectedIndex > firstIndex && firstIndex >= 0)
            { result.RemoveAt(selectedIndex); result.Insert(firstIndex, chosen); }
            for (var index = 0; index < result.Count; index++)
                if (result[index] is { } item && item.Kind == kind && item.Id != chosen.Id && item.IsVisible)
                    result[index] = item with { IsVisible = false };
        }
        return result;
    }

    private static string NormalizeTitle(string title)
    {
        var normalized = (title ?? "").Trim();
        if (normalized.Length is < 1 or > 80) throw new ArgumentException("名称应为 1 至 80 个字符。");
        return normalized;
    }

    private static void Validate(DesktopWidget item)
    {
        if (!Enum.IsDefined(item.Kind)) throw new ArgumentException("不支持的小组件类型。");
        if (!double.IsFinite(item.Scale) || item.Scale is < MinimumScale or > MaximumScale)
            throw new ArgumentException("小组件尺寸超出可调整范围。");
        if (item.Kind == DesktopWidgetKind.Timer &&
            (item.DurationSeconds is < 1 or > MaximumDurationSeconds ||
             item.RemainingSeconds < 0 || item.RemainingSeconds > item.DurationSeconds))
            throw new ArgumentException("倒计时时长应为 1 秒至 7 天。");
        if (item.Kind == DesktopWidgetKind.Date && item.TargetDate is null)
            throw new ArgumentException("请选择目标日期。");
        if (item.Kind == DesktopWidgetKind.AiUsage)
            (item.AiUsage ?? new AiUsageWidgetSettings()).Validate();
    }

    private static TaskCompletionSource CompletedSource()
    {
        var source = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        source.SetResult();
        return source;
    }
}

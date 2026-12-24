using NebulaLauncher.Application.Contracts;
using NebulaLauncher.Application.Settings;
using NebulaLauncher.Core.Models;

namespace NebulaLauncher.App.ViewModels;

public sealed record ShortcutSettingRow(string Id, string Name, HotkeyGesture? Gesture)
{
    public string Label => Gesture?.ToString() ?? "未设置";
    public bool CanClear => Id is "flip" or "lock" or "timer-widget" or "date-widget" or "system-status-widget" or "audio-spectrum-widget" or "ai-usage-widget";
    public string Hint => Id switch
    {
        "lock" => "启动与解锁共用组合键；清空仅停用快捷键启动。",
        "lock-unlock" => "此键不能留空；启用启动快捷键时，两者使用同一组合。",
        _ when CanClear => "可清空，清空后不响应启动快捷键。",
        _ => ""
    };
}

public sealed partial class MainViewModel
{
    private ShortcutConfiguration? _shortcutDraft;
    private bool _isSavingShortcuts;
    private bool _isRecordingShortcut;
    private string _shortcutStatus = "选择操作后点击“录入按键”，按下组合键，最后应用。";
    public Func<ShortcutConfiguration, Task>? SaveShortcutSettings { get; set; }
    public Func<ShortcutConfiguration, ShortcutApplyResult>? ApplyShortcutBindings { get; set; }
    public Func<IDisposable>? OpenShortcutUpdateScope { get; set; }
    public bool IsSavingShortcuts => _isSavingShortcuts;
    public bool IsRecordingShortcut { get => _isRecordingShortcut; set => SetProperty(ref _isRecordingShortcut, value); }
    public bool CanApplyShortcuts => !_isSavingShortcuts && !IsSavingLayout && (IsSettingsOpen || IsWidgetLibraryOpen);
    public string ScreenFlipHotkeyLabel => Settings.ScreenFlipHotkeyEnabled ? Settings.ScreenFlipHotkey.ToString() : "未设置";
    public string ScreenLockHotkeyLabel => Settings.ScreenLockHotkey.ToString();
    public string ShortcutStatus { get => _shortcutStatus; private set => SetProperty(ref _shortcutStatus, value); }
    public IReadOnlyList<ShortcutSettingRow> ShortcutRows
    {
        get
        {
            var draft = _shortcutDraft ?? ShortcutConfiguration.From(Settings);
            return new[] { new ShortcutSettingRow("launcher", "呼出／收起启动器", draft.Launcher),
                new ShortcutSettingRow("timer-widget", "时长倒计时", draft.TimerWidget),
                new ShortcutSettingRow("date-widget", "日期倒计时", draft.DateWidget),
                new ShortcutSettingRow("system-status-widget", "系统状态", draft.SystemStatusWidget),
                new ShortcutSettingRow("audio-spectrum-widget", "音频频谱", draft.AudioSpectrumWidget),
                new ShortcutSettingRow("ai-usage-widget", "AI 额度", draft.AiUsageWidget),
                new ShortcutSettingRow("flip", "屏幕翻转", draft.ScreenFlipHotkeyEnabled ? draft.ScreenFlip : null),
                new ShortcutSettingRow("lock", "临时锁屏启动", draft.ScreenLockHotkeyEnabled ? draft.ScreenLock : null),
                new ShortcutSettingRow("lock-unlock", "临时锁屏解锁", draft.ScreenLock) }
                .Concat(Enum.GetValues<SceneShortcutCommand>().Select(command => new ShortcutSettingRow(command.ToString(), command switch
                { SceneShortcutCommand.Activate => "启动／展开所选项", SceneShortcutCommand.Back => "返回分类总览", SceneShortcutCommand.Hide => "收起启动器",
                    SceneShortcutCommand.Left => "选择左侧", SceneShortcutCommand.Right => "选择右侧", SceneShortcutCommand.Up => "选择上一行／分类",
                    SceneShortcutCommand.Down => "选择下一行／分类", SceneShortcutCommand.PageUp => "向上翻页", _ => "向下翻页" }, draft.Scene.Get(command)))).ToArray();
        }
    }

    public bool SetShortcutDraft(string id, HotkeyGesture gesture)
    {
        if (!CanApplyShortcuts) return false;
        try
        {
            ShortcutConfiguration.ValidateGesture(gesture);
            var draft = _shortcutDraft ?? ShortcutConfiguration.From(Settings);
            HotkeyGesture Merge(HotkeyGesture? previous) => previous is null ? gesture
                : previous with { Modifiers = gesture.Modifiers, VirtualKey = gesture.VirtualKey };
            _shortcutDraft = id switch
            {
                "launcher" => draft with { Launcher = Merge(draft.Launcher) },
                "timer-widget" => draft with { TimerWidget = Merge(draft.TimerWidget) },
                "date-widget" => draft with { DateWidget = Merge(draft.DateWidget) },
                "system-status-widget" => draft with { SystemStatusWidget = Merge(draft.SystemStatusWidget) },
                "audio-spectrum-widget" => draft with { AudioSpectrumWidget = Merge(draft.AudioSpectrumWidget) },
                "ai-usage-widget" => draft with { AiUsageWidget = Merge(draft.AiUsageWidget) },
                "flip" => draft with { ScreenFlip = Merge(draft.ScreenFlip), ScreenFlipHotkeyEnabled = true },
                "lock" => draft with { ScreenLock = Merge(draft.ScreenLock), ScreenLockHotkeyEnabled = true },
                "lock-unlock" => draft with { ScreenLock = Merge(draft.ScreenLock) },
                _ when Enum.TryParse<SceneShortcutCommand>(id, out var command) && Enum.IsDefined(command) => draft with { Scene = draft.Scene.Set(command, Merge(draft.Scene.Get(command))) },
                _ => throw new ArgumentException("未知快捷操作。")
            };
            OnPropertyChanged(nameof(ShortcutRows)); ShortcutStatus = "按键已录入，点击“应用快捷键”保存并生效。"; return true;
        }
        catch (Exception exception) { ShortcutStatus = exception.Message; return false; }
    }

    public bool ClearShortcutDraft(string id)
    {
        if (!CanApplyShortcuts) return false;
        var draft = _shortcutDraft ?? ShortcutConfiguration.From(Settings);
        switch (id)
        {
            case "timer-widget": _shortcutDraft = draft with { TimerWidget = null }; break;
            case "date-widget": _shortcutDraft = draft with { DateWidget = null }; break;
            case "system-status-widget": _shortcutDraft = draft with { SystemStatusWidget = null }; break;
            case "audio-spectrum-widget": _shortcutDraft = draft with { AudioSpectrumWidget = null }; break;
            case "ai-usage-widget": _shortcutDraft = draft with { AiUsageWidget = null }; break;
            case "flip": _shortcutDraft = draft with { ScreenFlipHotkeyEnabled = false }; break;
            case "lock": _shortcutDraft = draft with { ScreenLockHotkeyEnabled = false }; break;
            default: ShortcutStatus = "此操作需要保留快捷键。"; return false;
        }
        OnPropertyChanged(nameof(ShortcutRows));
        ShortcutStatus = "启动快捷键已清空，点击“应用快捷键”保存。";
        return true;
    }

    public void ResetShortcutDrafts()
    {
        if (!CanApplyShortcuts) return;
        foreach (var row in ShortcutRows)
        {
            if (row.Id is "timer-widget" or "date-widget" or "system-status-widget" or "audio-spectrum-widget" or "ai-usage-widget") { ClearShortcutDraft(row.Id); continue; }
            var defaults = ShortcutConfiguration.Defaults;
            var gesture = row.Id switch { "launcher" => defaults.Launcher, "flip" => defaults.ScreenFlip, "lock" or "lock-unlock" => defaults.ScreenLock,
                _ => defaults.Scene.Get(Enum.Parse<SceneShortcutCommand>(row.Id)) };
            SetShortcutDraft(row.Id, gesture);
        }
        ShortcutStatus = "默认按键已填入，点击“应用快捷键”生效。";
    }

    /// <summary>The persisted per-widget binding, independent of an unfinished general settings draft.</summary>
    public ShortcutSettingRow GetWidgetShortcut(string id)
    {
        var current = ShortcutConfiguration.From(Settings);
        return id switch
        {
            "timer-widget" => new(id, "时长倒计时", current.TimerWidget),
            "date-widget" => new(id, "日期倒计时", current.DateWidget),
            "system-status-widget" => new(id, "系统状态", current.SystemStatusWidget),
            "audio-spectrum-widget" => new(id, "音频频谱", current.AudioSpectrumWidget),
            "ai-usage-widget" => new(id, "AI 额度", current.AiUsageWidget),
            "flip" => new(id, "屏幕翻转", current.ScreenFlipHotkeyEnabled ? current.ScreenFlip : null),
            "lock" => new(id, "临时锁屏启动", current.ScreenLockHotkeyEnabled ? current.ScreenLock : null),
            _ => throw new ArgumentException("未知小组件快捷键。", nameof(id))
        };
    }

    public Task<bool> ApplyWidgetShortcutAsync(string id, HotkeyGesture? gesture)
    {
        if (!CanApplyShortcuts) return Task.FromResult(false);
        var current = ShortcutConfiguration.From(Settings);
        try
        {
            // Validate the target even for a cleared binding; launcher/unlock/scene keys
            // must remain outside the widget's independently editable scope.
            _ = GetWidgetShortcut(id);
            if (gesture is not null) ShortcutConfiguration.ValidateGesture(gesture);
            HotkeyGesture? Merge(HotkeyGesture? previous) => gesture is null ? null : previous is null ? gesture
                : previous with { Modifiers = gesture.Modifiers, VirtualKey = gesture.VirtualKey };
            var proposed = id switch
            {
                "timer-widget" => current with { TimerWidget = Merge(current.TimerWidget) },
                "date-widget" => current with { DateWidget = Merge(current.DateWidget) },
                "system-status-widget" => current with { SystemStatusWidget = Merge(current.SystemStatusWidget) },
                "audio-spectrum-widget" => current with { AudioSpectrumWidget = Merge(current.AudioSpectrumWidget) },
                "ai-usage-widget" => current with { AiUsageWidget = Merge(current.AiUsageWidget) },
                "flip" => current with { ScreenFlip = Merge(current.ScreenFlip) ?? current.ScreenFlip, ScreenFlipHotkeyEnabled = gesture is not null },
                "lock" => current with { ScreenLock = Merge(current.ScreenLock) ?? current.ScreenLock, ScreenLockHotkeyEnabled = gesture is not null },
                _ => throw new ArgumentException("未知小组件快捷键。", nameof(id))
            };
            return ApplyShortcutConfigurationAsync(current, proposed, saved =>
            {
                if (_shortcutDraft is { } pending) _shortcutDraft = PatchWidgetShortcut(pending, saved, id, gesture is not null);
            });
        }
        catch (Exception exception) { ShortcutStatus = exception.Message; return Task.FromResult(false); }
    }

    public Task<bool> ApplyShortcutDraftsAsync()
    {
        if (!CanApplyShortcuts) return Task.FromResult(false);
        var current = ShortcutConfiguration.From(Settings);
        return ApplyShortcutConfigurationAsync(current, _shortcutDraft ?? current, _ => _shortcutDraft = null);
    }

    private static ShortcutConfiguration PatchWidgetShortcut(ShortcutConfiguration destination, ShortcutConfiguration saved, string id,
        bool replaceGesture) => id switch
    {
        "timer-widget" => destination with { TimerWidget = saved.TimerWidget },
        "date-widget" => destination with { DateWidget = saved.DateWidget },
        "system-status-widget" => destination with { SystemStatusWidget = saved.SystemStatusWidget },
        "audio-spectrum-widget" => destination with { AudioSpectrumWidget = saved.AudioSpectrumWidget },
        "ai-usage-widget" => destination with { AiUsageWidget = saved.AiUsageWidget },
        "flip" => destination with { ScreenFlip = replaceGesture ? saved.ScreenFlip : destination.ScreenFlip, ScreenFlipHotkeyEnabled = saved.ScreenFlipHotkeyEnabled },
        // Clearing activation does not edit the separately configurable unlock key.
        "lock" => destination with { ScreenLock = replaceGesture ? saved.ScreenLock : destination.ScreenLock, ScreenLockHotkeyEnabled = saved.ScreenLockHotkeyEnabled },
        _ => throw new ArgumentException("未知小组件快捷键。", nameof(id))
    };

    private async Task<bool> ApplyShortcutConfigurationAsync(ShortcutConfiguration current, ShortcutConfiguration draft,
        Action<ShortcutConfiguration> saved)
    {
        try { draft.ValidateForUpdate(current); }
        catch (Exception exception) { ShortcutStatus = exception.Message; return false; }
        _isSavingShortcuts = true; _isSavingLayout = true; NotifySavingLayout(); NotifyShortcuts();
        try
        {
            using var scope = OpenShortcutUpdateScope?.Invoke();
            var result = await ShortcutSettingsPolicy.ApplyAsync(current, draft,
                ApplyShortcutBindings ?? (_ => IsDemo ? new(true) : new(false, "快捷键接入尚未就绪。")),
                SaveShortcutSettings ?? (_ => IsDemo ? Task.CompletedTask : Task.FromException(new InvalidOperationException("快捷键存储尚未就绪。"))));
            if (!result.Success) { ShortcutStatus = result.Error ?? "快捷键未更新，原绑定保留。"; return false; }
            Settings = draft.Patch(Settings); saved(draft);
            ShortcutStatus = IsDemo ? "快捷键已在本次演示中生效，未写入用户设置。" : "快捷键已保存并立即生效。";
            HotkeyStatus = ""; NotifyShortcuts(); return true;
        }
        catch (Exception exception) { ShortcutStatus = "快捷键未更新：" + exception.Message; return false; }
        finally { _isSavingShortcuts = false; _isSavingLayout = false; NotifySavingLayout(); NotifyShortcuts(); }
    }

    private void NotifyShortcuts()
    {
        foreach (var name in new[] { nameof(ShortcutRows), nameof(CanApplyShortcuts), nameof(IsSavingShortcuts), nameof(HotkeyLabel),
            nameof(ScreenFlipHotkeyLabel), nameof(ScreenLockHotkeyLabel), nameof(Subheading), nameof(NavigationKeysLabel), nameof(KeyboardInstructions) }) OnPropertyChanged(name);
    }
}

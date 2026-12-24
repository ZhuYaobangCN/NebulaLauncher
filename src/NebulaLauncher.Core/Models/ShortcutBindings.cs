using System.Text.Json;
using System.Text.Json.Serialization;

namespace NebulaLauncher.Core.Models;

public enum SceneShortcutCommand { Activate, Back, Hide, Left, Right, Up, Down, PageUp, PageDown }

public sealed record SceneShortcutBindings
{
    public HotkeyGesture Activate { get; init; } = new(0, 0x0D);
    public HotkeyGesture Back { get; init; } = new(0, 0x08);
    public HotkeyGesture Hide { get; init; } = new(0, 0x1B);
    public HotkeyGesture Left { get; init; } = new(0, 0x25);
    public HotkeyGesture Right { get; init; } = new(0, 0x27);
    public HotkeyGesture Up { get; init; } = new(0, 0x26);
    public HotkeyGesture Down { get; init; } = new(0, 0x28);
    public HotkeyGesture PageUp { get; init; } = new(0, 0x21);
    public HotkeyGesture PageDown { get; init; } = new(0, 0x22);
    [JsonExtensionData] public Dictionary<string, JsonElement>? AdditionalData { get; init; }

    public HotkeyGesture Get(SceneShortcutCommand command) => command switch
    {
        SceneShortcutCommand.Activate => Activate, SceneShortcutCommand.Back => Back, SceneShortcutCommand.Hide => Hide,
        SceneShortcutCommand.Left => Left, SceneShortcutCommand.Right => Right, SceneShortcutCommand.Up => Up,
        SceneShortcutCommand.Down => Down, SceneShortcutCommand.PageUp => PageUp, _ => PageDown
    };

    public SceneShortcutBindings Set(SceneShortcutCommand command, HotkeyGesture gesture) => command switch
    {
        SceneShortcutCommand.Activate => this with { Activate = gesture }, SceneShortcutCommand.Back => this with { Back = gesture },
        SceneShortcutCommand.Hide => this with { Hide = gesture }, SceneShortcutCommand.Left => this with { Left = gesture },
        SceneShortcutCommand.Right => this with { Right = gesture }, SceneShortcutCommand.Up => this with { Up = gesture },
        SceneShortcutCommand.Down => this with { Down = gesture }, SceneShortcutCommand.PageUp => this with { PageUp = gesture },
        _ => this with { PageDown = gesture }
    };

    public SceneShortcutCommand? Match(uint virtualKey, HotkeyModifiers modifiers)
    {
        foreach (var command in Enum.GetValues<SceneShortcutCommand>())
        { var gesture = Get(command); if (gesture.VirtualKey == virtualKey && gesture.Modifiers == modifiers) return command; }
        return null;
    }
}

public sealed record ShortcutConfiguration(HotkeyGesture Launcher, HotkeyGesture ScreenFlip, HotkeyGesture ScreenLock,
    SceneShortcutBindings Scene)
{
    public bool ScreenFlipHotkeyEnabled { get; init; } = true;
    public bool ScreenLockHotkeyEnabled { get; init; } = true;
    public HotkeyGesture? TimerWidget { get; init; }
    public HotkeyGesture? DateWidget { get; init; }
    public HotkeyGesture? SystemStatusWidget { get; init; }
    public HotkeyGesture? AudioSpectrumWidget { get; init; }
    public HotkeyGesture? AiUsageWidget { get; init; }
    public static ShortcutConfiguration Defaults { get; } = new(HotkeyGesture.Default, HotkeyGesture.ScreenFlip, HotkeyGesture.ScreenLock, new());
    public static ShortcutConfiguration From(LauncherSettings settings) => new(settings.Hotkey, settings.ScreenFlipHotkey, settings.ScreenLockHotkey, settings.SceneShortcuts)
    {
        ScreenFlipHotkeyEnabled = settings.ScreenFlipHotkeyEnabled,
        ScreenLockHotkeyEnabled = settings.ScreenLockHotkeyEnabled,
        TimerWidget = settings.TimerWidgetHotkey,
        DateWidget = settings.DateWidgetHotkey,
        SystemStatusWidget = settings.SystemStatusWidgetHotkey,
        AudioSpectrumWidget = settings.AudioSpectrumWidgetHotkey,
        AiUsageWidget = settings.AiUsageWidgetHotkey
    };
    public LauncherSettings Patch(LauncherSettings settings) => settings with
    {
        Hotkey = Launcher, ScreenFlipHotkey = ScreenFlip, ScreenLockHotkey = ScreenLock, SceneShortcuts = Scene,
        ScreenFlipHotkeyEnabled = ScreenFlipHotkeyEnabled, ScreenLockHotkeyEnabled = ScreenLockHotkeyEnabled,
        TimerWidgetHotkey = TimerWidget, DateWidgetHotkey = DateWidget, SystemStatusWidgetHotkey = SystemStatusWidget,
        AudioSpectrumWidgetHotkey = AudioSpectrumWidget, AiUsageWidgetHotkey = AiUsageWidget
    };
    public static bool Same(HotkeyGesture first, HotkeyGesture second) => first.Modifiers == second.Modifiers && first.VirtualKey == second.VirtualKey;

    public void Validate(bool reserveRecentDigits = true)
    {
        // The lock gesture also unlocks the input guard and remains reserved even when
        // its optional activation registration is cleared.
        var globals = new List<HotkeyGesture> { Launcher, ScreenLock };
        ValidateGlobalGesture(ScreenFlip);
        if (ScreenFlipHotkeyEnabled) globals.Add(ScreenFlip);
        if (TimerWidget is { } timer) globals.Add(timer);
        if (DateWidget is { } date) globals.Add(date);
        if (SystemStatusWidget is { } systemStatus) globals.Add(systemStatus);
        if (AudioSpectrumWidget is { } audioSpectrum) globals.Add(audioSpectrum);
        if (AiUsageWidget is { } aiUsage) globals.Add(aiUsage);
        foreach (var gesture in globals)
            ValidateGlobalGesture(gesture);
        if (globals.Select(Key).Distinct().Count() != globals.Count) throw new ArgumentException("全局快捷键和解锁按键不能重复。");
        var local = Enum.GetValues<SceneShortcutCommand>().Select(command => (command, gesture: Scene.Get(command))).ToArray();
        foreach (var (command, gesture) in local)
        {
            ValidateGesture(gesture);
            if (reserveRecentDigits && RecentApplicationIndex(gesture.VirtualKey, gesture.Modifiers) is not null)
                throw new ArgumentException("数字 1–9、0 与小键盘数字用于最近使用的应用，请搭配修饰键。");
            if (gesture.VirtualKey is >= 0x41 and <= 0x5A && (gesture.Modifiers & ~HotkeyModifiers.Shift) == 0)
                throw new ArgumentException("单字母与 Shift＋字母用于检索，请搭配其他修饰键。");
            if (gesture.VirtualKey == 0xBA && (gesture.Modifiers & ~HotkeyModifiers.Shift) == 0)
                throw new ArgumentException("分号与 Shift＋分号用于数字/符号检索，请搭配 Ctrl、Alt 或 Win。");
            if (gesture.VirtualKey == 0x1B && gesture.Modifiers == 0 && command != SceneShortcutCommand.Hide)
                throw new ArgumentException("Esc 保留为关闭或取消，请选择其他按键。");
            if (globals.Any(global => Same(global, gesture))) throw new ArgumentException("场景快捷键不能与全局快捷键重复。");
        }
        if (local.Select(entry => Key(entry.gesture)).Distinct().Count() != local.Length) throw new ArgumentException("场景快捷键不能重复。");
    }

    public void ValidateForUpdate(ShortcutConfiguration current)
    {
        ArgumentNullException.ThrowIfNull(current);
        Validate(reserveRecentDigits: false);
        foreach (var command in Enum.GetValues<SceneShortcutCommand>())
        {
            var gesture = Scene.Get(command);
            if (RecentApplicationIndex(gesture.VirtualKey, gesture.Modifiers) is not null && !Same(gesture, current.Scene.Get(command)))
                throw new ArgumentException("数字 1–9、0 与小键盘数字用于最近使用的应用，请搭配修饰键。");
        }
    }

    public static void ValidateGesture(HotkeyGesture gesture)
    {
        ArgumentNullException.ThrowIfNull(gesture);
        if (((uint)gesture.Modifiers & ~15u) != 0 || gesture.VirtualKey is not
            (0x08 or 0x09 or 0x0D or 0x1B or >= 0x20 and <= 0x28 or 0x2D or 0x2E or >= 0x30 and <= 0x39 or >= 0x41 and <= 0x5A or >= 0x60 and <= 0x69 or >= 0x70 and <= 0x87 or 0xBA))
            throw new ArgumentException("请选择字母、数字、分号、功能键或常用导航键，并按需搭配修饰键。");
    }
    public static int? RecentApplicationIndex(uint virtualKey, HotkeyModifiers modifiers)
    {
        if (modifiers != 0) return null;
        var digit = virtualKey switch
        {
            >= 0x30 and <= 0x39 => (int)(virtualKey - 0x30),
            >= 0x60 and <= 0x69 => (int)(virtualKey - 0x60),
            _ => -1
        };
        return digit < 0 ? null : digit == 0 ? 9 : digit - 1;
    }
    public static void ValidateGlobalGesture(HotkeyGesture gesture)
    {
        ValidateGesture(gesture);
        if (gesture.Modifiers == 0) throw new ArgumentException("全局快捷键至少需要一个修饰键（Ctrl、Alt、Shift 或 Win）。");
        if (gesture.VirtualKey is >= 0x41 and <= 0x5A && gesture.Modifiers == HotkeyModifiers.Shift)
            throw new ArgumentException("Shift＋字母用于检索反向轮选，请搭配 Ctrl、Alt 或 Win。");
        if (gesture.VirtualKey == 0xBA && gesture.Modifiers == HotkeyModifiers.Shift)
            throw new ArgumentException("Shift＋分号用于检索反向轮选，请搭配 Ctrl、Alt 或 Win。");
        if (gesture.VirtualKey == 0x4C && gesture.Modifiers == HotkeyModifiers.Windows ||
            gesture.VirtualKey == 0x2E && gesture.Modifiers == (HotkeyModifiers.Control | HotkeyModifiers.Alt) ||
            gesture.VirtualKey == 0x1B && gesture.Modifiers == (HotkeyModifiers.Control | HotkeyModifiers.Shift))
            throw new ArgumentException("该组合由 Windows 系统保留，请选择其他快捷键。");
    }
    private static (HotkeyModifiers, uint) Key(HotkeyGesture gesture) => (gesture.Modifiers, gesture.VirtualKey);
}

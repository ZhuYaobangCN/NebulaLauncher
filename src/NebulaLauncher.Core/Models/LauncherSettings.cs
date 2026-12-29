using System.Text.Json;
using System.Text.Json.Serialization;
using NebulaLauncher.Core.Appearance;
using NebulaLauncher.Core.Interaction;
using NebulaLauncher.Core.Plugins;

namespace NebulaLauncher.Core.Models;

[Flags]
public enum HotkeyModifiers : uint { Alt = 1, Control = 2, Shift = 4, Windows = 8 }

public sealed record HotkeyGesture(HotkeyModifiers Modifiers, uint VirtualKey)
{
    [JsonExtensionData] public Dictionary<string, JsonElement>? AdditionalData { get; init; }
    public static HotkeyGesture Default { get; } = new(HotkeyModifiers.Control | HotkeyModifiers.Alt, 0x20);
    public static HotkeyGesture ScreenFlip { get; } = new(HotkeyModifiers.Control | HotkeyModifiers.Alt, 0x26);
    public static HotkeyGesture ScreenLock { get; } = new(HotkeyModifiers.Control | HotkeyModifiers.Shift, 0x4C);

    public override string ToString()
    {
        var parts = new List<string>();
        if (Modifiers.HasFlag(HotkeyModifiers.Control)) parts.Add("Ctrl");
        if (Modifiers.HasFlag(HotkeyModifiers.Alt)) parts.Add("Alt");
        if (Modifiers.HasFlag(HotkeyModifiers.Shift)) parts.Add("Shift");
        if (Modifiers.HasFlag(HotkeyModifiers.Windows)) parts.Add("Win");
        parts.Add(VirtualKey switch { 0x08 => "Backspace", 0x09 => "Tab", 0x0D => "Enter", 0x1B => "Esc", 0x20 => "Space",
            0x21 => "PageUp", 0x22 => "PageDown", 0x23 => "End", 0x24 => "Home", 0x25 => "←", 0x26 => "↑", 0x27 => "→", 0x28 => "↓",
            0x2D => "Insert", 0x2E => "Delete", 0xBA => ";", >= 0x30 and <= 0x39 or >= 0x41 and <= 0x5A => ((char)VirtualKey).ToString(),
            >= 0x60 and <= 0x69 => $"NumPad {VirtualKey - 0x60}",
            >= 0x70 and <= 0x87 => $"F{VirtualKey - 0x6F}", _ => $"0x{VirtualKey:X2}" });
        return string.Join(" + ", parts);
    }
}

public sealed record LayoutOptions
{
    [JsonIgnore] public double LeftInset { get; init; }
    [JsonIgnore] public double TopInset { get; init; }
    public double CategoryRadius { get; init; } = 76;
    public double ApplicationRadius { get; init; } = 48;
    public double ApplicationIconScalePercent { get; init; } = 50;
    public double Gap { get; init; } = 16;
    public double RingRadiusRatio { get; init; } = 0.68;
    public double Padding { get; init; } = 28;
    public int HoverDelayMilliseconds { get; init; } = 140;
    public int AnimationMilliseconds { get; init; } = 180;
    [JsonExtensionData] public Dictionary<string, JsonElement>? AdditionalData { get; init; }

    public void Validate()
    {
        if (!double.IsFinite(LeftInset) || LeftInset < 0 || !double.IsFinite(TopInset) || TopInset < 0 ||
            !double.IsFinite(CategoryRadius) || CategoryRadius < 16 ||
            !double.IsFinite(ApplicationRadius) || ApplicationRadius < 16 ||
            !double.IsFinite(ApplicationIconScalePercent) || ApplicationIconScalePercent is < 35 or > 60 ||
            !double.IsFinite(Gap) || Gap < 0 ||
            !double.IsFinite(Padding) || Padding < 0 ||
            !double.IsFinite(RingRadiusRatio) || RingRadiusRatio is <= 0 or >= 1 ||
            HoverDelayMilliseconds is < 0 or > 2000 || AnimationMilliseconds is < 0 or > 2000)
            throw new ArgumentOutOfRangeException(nameof(LayoutOptions), "Invalid layout settings.");
    }
}

public sealed record LauncherSettings
{
    public HotkeyGesture Hotkey { get; init; } = HotkeyGesture.Default;
    public HotkeyGesture ScreenFlipHotkey { get; init; } = HotkeyGesture.ScreenFlip;
    public HotkeyGesture ScreenLockHotkey { get; init; } = HotkeyGesture.ScreenLock;
    public bool ScreenFlipHotkeyEnabled { get; init; } = true;
    public bool ScreenLockHotkeyEnabled { get; init; } = true;
    public HotkeyGesture? TimerWidgetHotkey { get; init; }
    public HotkeyGesture? DateWidgetHotkey { get; init; }
    public HotkeyGesture? SystemStatusWidgetHotkey { get; init; }
    public HotkeyGesture? AudioSpectrumWidgetHotkey { get; init; }
    public HotkeyGesture? AiUsageWidgetHotkey { get; init; }
    public bool ScreenFlipEnabled { get; init; } = true;
    public bool ScreenLockEnabled { get; init; } = true;
    public SceneShortcutBindings SceneShortcuts { get; init; } = new();
    public IReadOnlyList<MediaFolderEntry> MediaLibrary { get; init; } = [];
    public bool MediaLibraryInitialized { get; init; }
    public IReadOnlyList<string> RecentApplicationIds { get; init; } = [];
    public IReadOnlyDictionary<string, ApplicationUsageRecord> ApplicationUsage { get; init; } =
        new Dictionary<string, ApplicationUsageRecord>(StringComparer.Ordinal);
    public IReadOnlyList<DesktopWidget> Widgets { get; init; } = [];
    public IReadOnlyList<ExternalPluginInstanceState> ExternalPlugins { get; init; } = [];
    public LauncherComponentSettings Components { get; init; } = new();
    public bool CenterCursorOnOpen { get; init; } = true;
    public LayoutOptions Layout { get; init; } = new();
    public IReadOnlyList<ApplicationSource> Sources { get; init; } = [];
    public bool AutoSyncSources { get; init; }
    public double TransparencyPercent { get; init; } = 20;
    public string SkinId { get; init; } = LauncherSkins.DefaultId;
    public string? CustomWallpaperPath { get; init; }
    [JsonExtensionData] public Dictionary<string, JsonElement>? AdditionalData { get; init; }
    public MihomoConnectionSettings ProxyConnection { get; init; } = new();

    public void Validate()
    {
        Layout.Validate();
        if (!double.IsFinite(TransparencyPercent) || TransparencyPercent is < 0 or > 80)
            throw new ArgumentOutOfRangeException(nameof(TransparencyPercent), "透明度应在 0% 到 80% 之间。");
    }
}

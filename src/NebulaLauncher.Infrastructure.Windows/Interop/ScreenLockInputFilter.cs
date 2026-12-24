using NebulaLauncher.Core.Models;

namespace NebulaLauncher.Infrastructure.Windows.Interop;

public readonly record struct LockedKeyAction(bool Suppress, bool RequestUnlock = false, bool ReportActivity = true);
public readonly record struct LockedMouseAction(bool Suppress, bool ReportActivity);

// Pure routing logic: no hooks, key injection or desktop changes in tests.
public sealed class ScreenLockInputFilter
{
    private readonly HashSet<uint> _pressed;
    private readonly HashSet<uint> _initial;
    private readonly HashSet<uint> _blocked = [];
    private readonly HotkeyGesture _unlockGesture;
    public bool HasBlockedKeys => _blocked.Count > 0;
    public ScreenLockInputFilter(IEnumerable<uint>? initiallyPressed = null, HotkeyGesture? unlockGesture = null)
    {
        _unlockGesture = unlockGesture ?? HotkeyGesture.ScreenLock;
        ShortcutConfiguration.ValidateGesture(_unlockGesture);
        _pressed = (initiallyPressed ?? []).Select(Normalize).ToHashSet();
        _initial = new(_pressed);
    }

    public LockedKeyAction Keyboard(uint key, bool down)
    {
        key = Normalize(key);
        if (!down)
        {
            _pressed.Remove(key);
            _blocked.Remove(key);
            // Releases for keys already visible to Windows must not leave modifiers stuck.
            var initial = _initial.Remove(key);
            return new(!initial, ReportActivity: !initial);
        }
        var repeated = !_pressed.Add(key);
        if (!_initial.Contains(key)) _blocked.Add(key);
        var modifiers = (HotkeyModifiers)0;
        if (_pressed.Overlaps([0xA2, 0xA3])) modifiers |= HotkeyModifiers.Control;
        if (_pressed.Overlaps([0xA0, 0xA1])) modifiers |= HotkeyModifiers.Shift;
        if (_pressed.Overlaps([0xA4, 0xA5])) modifiers |= HotkeyModifiers.Alt;
        if (_pressed.Overlaps([0x5B, 0x5C])) modifiers |= HotkeyModifiers.Windows;
        var unlock = !repeated && key == _unlockGesture.VirtualKey && modifiers == _unlockGesture.Modifiers;
        return new(true, unlock, !_initial.Contains(key) && !unlock);
    }

    public bool SuppressMouse(uint message, uint xButton = 0) => Mouse(message, xButton).Suppress;
    public LockedMouseAction Mouse(uint message, uint xButton = 0)
    {
        if (message == 0x0200) return new(false, false); // Movement stays available without showing or extending a warning.
        var key = message switch { 0x0202 => 1u, 0x0205 => 2u, 0x0208 => 4u,
            0x020C => xButton == 1 ? 5u : 6u, _ => 0u };
        if (key != 0 && _initial.Remove(key)) { _pressed.Remove(key); return new(false, false); }
        return new(true, true);
    }

    // Unlock may complete on key-down. Consume held-key repeats and final key-ups
    // until the unlocking chord is released, so it cannot type into the desktop or relock it.
    public bool SuppressDuringRelease(uint key, bool down)
    {
        key = Normalize(key);
        if (!_blocked.Contains(key) && !(key == _unlockGesture.VirtualKey && HasBlockedKeys)) return false;
        if (down) _blocked.Add(key); else _blocked.Remove(key);
        return true;
    }

    private static uint Normalize(uint key) => key switch { 0x10 => 0xA0, 0x11 => 0xA2, 0x12 => 0xA4, _ => key };
}

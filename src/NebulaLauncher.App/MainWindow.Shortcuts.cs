using System.Windows.Input;
using NebulaLauncher.Core.Models;

namespace NebulaLauncher.App;

public partial class MainWindow
{
    private uint? _heldSceneActivationKey;
    internal SceneShortcutCommand? MatchSceneShortcut(KeyEventArgs e) => _viewModel.Settings.SceneShortcuts.Match(
        VirtualKey(e), Modifiers(Keyboard.Modifiers));
    internal bool IsHeldSceneActivationKey(KeyEventArgs e) => _heldSceneActivationKey == VirtualKey(e);
    internal void BeginSceneActivationHold(KeyEventArgs e) => _heldSceneActivationKey = VirtualKey(e);
    internal void ReleaseSceneActivationHold(KeyEventArgs e)
    { if (IsHeldSceneActivationKey(e)) _heldSceneActivationKey = null; }
    internal void ResetSceneActivationHold() => _heldSceneActivationKey = null;
    internal static uint VirtualKey(KeyEventArgs e) => (uint)KeyInterop.VirtualKeyFromKey(e.Key == Key.System ? e.SystemKey : e.Key);
    internal static HotkeyModifiers Modifiers(ModifierKeys modifiers) =>
        ((modifiers & ModifierKeys.Control) != 0 ? HotkeyModifiers.Control : 0) |
        ((modifiers & ModifierKeys.Alt) != 0 ? HotkeyModifiers.Alt : 0) |
        ((modifiers & ModifierKeys.Shift) != 0 ? HotkeyModifiers.Shift : 0) |
        ((modifiers & ModifierKeys.Windows) != 0 ? HotkeyModifiers.Windows : 0);
}

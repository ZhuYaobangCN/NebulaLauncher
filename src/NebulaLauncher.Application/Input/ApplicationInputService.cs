using NebulaLauncher.Application.Contracts;
using NebulaLauncher.Core.Models;

namespace NebulaLauncher.Application.Input;

public sealed class ApplicationInputService
{
    private readonly IInputMethodController _controller;
    private IReadOnlyList<ApplicationInputBinding> _bindings = [];
    private long _lastWindow;
    private bool _suspended;
    public ApplicationInputService(IInputMethodController controller) => _controller = controller;
    public event Action<string>? Failed;

    public void SetBindings(IReadOnlyList<ApplicationInputBinding> bindings)
    { _bindings = bindings; _lastWindow = 0; }

    public void Suspend(bool suspended) { _suspended = suspended; _lastWindow = 0; }

    public void Enter(ForegroundApplication foreground)
    {
        if (_suspended || foreground.WindowToken == 0) return;
        if (_lastWindow == foreground.WindowToken) return;
        _lastWindow = foreground.WindowToken;
        var matching = _bindings.Where(b => string.Equals(b.ExecutablePath, foreground.ExecutablePath, StringComparison.OrdinalIgnoreCase)).ToArray();
        if (matching.Length == 0) return;
        if (matching.Select(b => b.Rule.ProfileId).Distinct(StringComparer.Ordinal).Count() != 1)
        { Failed?.Invoke("同一程序的多个入口配置了不同输入法，请统一配置；本次保留当前输入法。"); return; }
        try
        {
            if (!_controller.Apply(foreground, matching[0].Rule.ProfileId, out var error))
                Failed?.Invoke(error ?? "输入法切换未完成，已保留当前输入法。");
        }
        catch (Exception) { Failed?.Invoke("输入法切换未完成，已保留当前输入法。"); }
    }

    public void LeavingLauncher() => _lastWindow = 0;
}

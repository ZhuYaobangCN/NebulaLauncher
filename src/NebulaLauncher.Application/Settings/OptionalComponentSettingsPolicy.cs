using NebulaLauncher.Core.Models;

namespace NebulaLauncher.Application.Settings;

public sealed record OptionalComponentChangeResult(bool Success, bool Enabled, string? Error = null);

public static class OptionalComponentSettingsPolicy
{
    public static async Task<OptionalComponentChangeResult> ApplyAsync(
        OptionalLauncherComponent component,
        bool current,
        bool requested,
        Func<OptionalLauncherComponent, bool, OptionalComponentChangeResult> apply,
        Func<OptionalLauncherComponent, bool, Task> save)
    {
        if (current == requested) return new(true, current);
        OptionalComponentChangeResult applied;
        try { applied = apply(component, requested); }
        catch (Exception exception) { return new(false, current, exception.Message); }
        if (!applied.Success) return new(false, applied.Enabled, applied.Error ?? "组件状态未更改。");
        try
        {
            await save(component, requested);
            return new(true, applied.Enabled);
        }
        catch (Exception exception)
        {
            try
            {
                var rolledBack = apply(component, current);
                return new(false, rolledBack.Enabled, rolledBack.Success
                    ? "组件设置未能保存，已恢复原状态：" + exception.Message
                    : "组件设置未能保存，且恢复原状态失败：" + (rolledBack.Error ?? exception.Message));
            }
            catch (Exception rollbackException)
            {
                return new(false, applied.Enabled, "组件设置未能保存，且恢复原状态失败：" + rollbackException.Message);
            }
        }
    }
}

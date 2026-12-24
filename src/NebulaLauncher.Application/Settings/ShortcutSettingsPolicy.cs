using NebulaLauncher.Application.Contracts;
using NebulaLauncher.Core.Models;

namespace NebulaLauncher.Application.Settings;

public static class ShortcutSettingsPolicy
{
    public static async Task<ShortcutApplyResult> ApplyAsync(ShortcutConfiguration current, ShortcutConfiguration proposed,
        Func<ShortcutConfiguration, ShortcutApplyResult> apply, Func<ShortcutConfiguration, Task> save)
    {
        proposed.ValidateForUpdate(current);
        var applied = apply(proposed);
        if (!applied.Success) return applied;
        try { await save(proposed); return new(true); }
        catch (Exception exception)
        {
            ShortcutApplyResult restored;
            try { restored = apply(current); }
            catch (Exception restoreException) { restored = new(false, restoreException.Message, false); }
            return new(false, "快捷键未保存：" + exception.Message + (restored.Success ? " 原绑定已恢复。" : " 原绑定恢复失败：" + restored.Error), restored.Success);
        }
    }
}

using NebulaLauncher.Core.Models;

namespace NebulaLauncher.Application.Settings;

public sealed record AuxiliaryFeatureChangeResult(bool Success, bool Enabled, string? Error = null);

public static class AuxiliaryFeatureSettingsPolicy
{
    public static async Task<AuxiliaryFeatureChangeResult> ApplyAsync(AuxiliaryFeature feature, bool previous, bool requested,
        Func<AuxiliaryFeature, bool, AuxiliaryFeatureChangeResult> apply, Func<AuxiliaryFeature, bool, Task> save)
    {
        var changed = apply(feature, requested);
        if (!changed.Success) return changed;
        try { await save(feature, requested); return changed; }
        catch (Exception)
        {
            AuxiliaryFeatureChangeResult restored;
            try { restored = apply(feature, previous); }
            catch (Exception) { restored = new(false, changed.Enabled, "请重新检查功能状态。"); }
            return new(false, restored.Enabled, restored.Success
                ? "未能保存，已恢复原开关。"
                : "未能保存，原开关未能恢复。" + restored.Error);
        }
    }
}

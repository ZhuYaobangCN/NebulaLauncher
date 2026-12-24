using NebulaLauncher.Core.Models;

namespace NebulaLauncher.Application.Network;

public static class NetworkLaunchPolicy
{
    public static string Describe(AppNetworkRule? rule) => rule?.Kind switch
    {
        NetworkConditionKind.ProxyOff => "关闭系统代理和 TUN",
        NetworkConditionKind.SelectedProxy => $"{rule.Group} → {rule.Selection}",
        _ => "不限制网络"
    };

    public static NetworkCheckResult Check(AppNetworkRule? rule, NetworkEnvironmentState state)
    {
        var required = Describe(rule);
        if (rule is null || rule.Kind == NetworkConditionKind.None)
            return new(NetworkCheckStatus.Satisfied, "可以启动。", "不限制网络", required);
        try { rule.Validate(); }
        catch (ArgumentException) { return new(NetworkCheckStatus.Unknown, "启动条件无效，请在设置中重新选择。", "无法确认", required); }
        static string Flag(bool? value) => value is true ? "开启" : value is false ? "关闭" : "未知";
        var current = $"系统代理：{Flag(state.SystemProxyEnabled)} · TUN：{Flag(state.TunEnabled)}";
        if (state.Error is not null) return new(NetworkCheckStatus.Unknown, state.Error, current, required);
        if (rule.Kind == NetworkConditionKind.ProxyOff)
        {
            if (state.SystemProxyEnabled is true || state.TunEnabled is true)
                return new(NetworkCheckStatus.Mismatch, "请在 Clash Verge Rev 中关闭系统代理和 TUN，然后重新检查。", current, required);
            if (state.SystemProxyEnabled is null || state.TunEnabled is null)
                return new(NetworkCheckStatus.Unknown, "无法确认代理是否关闭。请保持 Clash Verge Rev 运行并连接控制接口，再关闭系统代理和 TUN。", current, required);
            return new(NetworkCheckStatus.Satisfied, "已确认系统代理和 TUN 关闭。", current, required);
        }
        var group = state.Groups.FirstOrDefault(g => g.Name == rule.Group);
        if (group is null || !group.CanSelect || !group.Members.Contains(rule.Selection, StringComparer.Ordinal))
            return new(NetworkCheckStatus.Mismatch, "代理组或节点不可用，请检查订阅或重新设置启动条件。", current, required);
        current += $"\n{group.Name} → {group.Selected ?? "未知"} · 模式：{state.Mode ?? "未知"}";
        var canSwitch = group.Selected != rule.Selection;
        if (state.Mode is not ("rule" or "global") || state.Mode == "global" && group.Name != "GLOBAL")
            return new(NetworkCheckStatus.Mismatch, "当前模式不会使用指定代理组；请在 Clash Verge Rev 中调整模式。", current, required);
        if (state.SystemProxyEnabled is not true && state.TunEnabled is not true)
            return new(state.SystemProxyEnabled is null || state.TunEnabled is null ? NetworkCheckStatus.Unknown : NetworkCheckStatus.Mismatch,
                "尚未确认代理接管已开启，请开启系统代理或 TUN 后重新检查。", current, required, canSwitch);
        if (canSwitch) return new(NetworkCheckStatus.Mismatch, "当前选择不符合应用要求，可以切换后重新检查。", current, required, true);
        return new(NetworkCheckStatus.Satisfied, "代理配置条件已满足。", current, required);
    }
}

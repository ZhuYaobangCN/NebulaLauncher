using NebulaLauncher.Application.Network;
using NebulaLauncher.Core.Interaction;
using NebulaLauncher.Core.Models;

namespace NebulaLauncher.App.ViewModels;

public sealed partial class MainViewModel
{
    private LauncherItem? _pendingLaunch;
    private AppNetworkRule? _pendingRule;
    private NetworkCheckResult? _launchCheck;
    private CancellationTokenSource? _launchCancellation;
    private bool _isCheckingNetwork;
    public NetworkSettingsViewModel Network { get; }
    public Func<MihomoConnectionSettings, Task>? SaveProxyConnection { get; set; }
    public bool IsLaunchPromptOpen => _pendingLaunch is not null;
    public bool IsCheckingNetwork => _isCheckingNetwork;
    public bool CanCheckNetwork => !_isCheckingNetwork;
    public bool CanSwitchNetwork => !_isCheckingNetwork && _launchCheck?.CanSwitch == true;
    public bool CanBypassNetwork => !_isCheckingNetwork && _pendingRule?.AllowBypass == true;
    public string LaunchApplicationName => _pendingLaunch?.Name ?? "";
    public string LaunchMessage => _isCheckingNetwork ? "正在检查网络条件…" : _launchCheck?.Message ?? "正在检查网络条件…";
    public string LaunchCurrent => _launchCheck?.Current ?? "正在读取代理状态";
    public string LaunchRequired => NetworkLaunchPolicy.Describe(_pendingRule);
    public void ReportNetworkClientError(string message)
    {
        if (_launchCheck is not null) { _launchCheck = _launchCheck with { Message = message }; NotifyLaunchPrompt(); }
        else Network.Status = message;
    }

    private void RefreshNetworkApplications() => Network.SetApplications(_catalog.Items.Select(i => new NetworkApplicationEntry(i.Id, i.Name,
        _catalog.Categories.FirstOrDefault(c => c.Id == i.CategoryId)?.Name ?? "", NetworkLaunchPolicy.Describe(_positions.GetValueOrDefault(i.Id)?.NetworkRule))).ToArray(),
        _positions.Where(p => p.Value.NetworkRule is not null).ToDictionary(p => p.Key, p => p.Value.NetworkRule, StringComparer.Ordinal));

    private async Task<bool> SaveProxyConnectionAsync(MihomoConnectionSettings connection)
    {
        await _appearanceSaveGate.WaitAsync();
        try
        {
            if (SaveProxyConnection is not null) await SaveProxyConnection(connection);
            else if (!IsDemo) throw new InvalidOperationException("设置存储尚未就绪。" );
            Settings = Settings with { ProxyConnection = connection };
            return true;
        }
        catch (Exception) { return false; }
        finally { _appearanceSaveGate.Release(); }
    }

    private async Task<bool> SaveNetworkRuleAsync(string id, AppNetworkRule? rule)
    {
        if (!IsApplicationSettingsOpen || _applicationSettingsId != id || IsSavingLayout || !_catalog.Items.Any(i => i.Id == id)) return false;
        _isSavingLayout = true; NotifySavingLayout();
        try
        {
            var change = (_positions.GetValueOrDefault(id) ?? new UserCustomization(id)) with { NetworkRule = rule };
            if (SaveLayoutAsync is not null) await SaveLayoutAsync([change]);
            else if (!IsDemo) throw new InvalidOperationException();
            _positions[id] = change; RefreshProjection();
            NotifyApplicationContextSummaries();
            return true;
        }
        catch (Exception) { return false; }
        finally { _isSavingLayout = false; NotifySavingLayout(); }
    }

    private void LaunchNow(LauncherItem item)
    {
        try
        {
            if (_activationWindow is { } window && _runtime is not null)
            {
                if (!_runtime.TryActivate(window)) throw new InvalidOperationException("窗口已关闭或无法切到前台，请重新选择应用；未新开实例。");
                LastActivationStatus = $"上次：已直接切回 {item.Name} 的已有窗口。";
            }
            else
            {
                _launcher.Launch(item);
                LastActivationStatus = _positions.GetValueOrDefault(item.Id)?.LaunchOptions?.PreferExistingWindow != false && RuntimePresence.GetValueOrDefault(item.Id)?.ProcessRunning == true
                    ? $"上次：{item.Name} 检测为后台运行，已通过原入口请求打开或恢复。"
                    : $"上次：已请求打开 {item.Name} 的原入口。";
            }
            OnPropertyChanged(nameof(LastActivationStatus));
            RecordRecentApplication(item);
            Hide();
        }
        catch (Exception exception) when (exception is InvalidOperationException or IOException or System.ComponentModel.Win32Exception)
        { CancelPendingLaunch(); Status = exception.Message; }
    }

    public Task RecheckNetworkAsync() => CheckPendingLaunchAsync();
    public Task SwitchNetworkAndLaunchAsync() => CanSwitchNetwork ? CheckPendingLaunchAsync(true) : Task.CompletedTask;

    private async Task CheckPendingLaunchAsync(bool switchSelection = false)
    {
        if (_pendingLaunch is not { } item || _pendingRule is not { } rule || _launchCancellation is not { } cancellation || _isCheckingNetwork) return;
        _isCheckingNetwork = true; NotifyLaunchPrompt();
        var token = cancellation.Token;
        try
        {
            var state = await Network.ReadAsync(token);
            token.ThrowIfCancellationRequested();
            var check = NetworkLaunchPolicy.Check(rule, state);
            if (switchSelection && check.CanSwitch)
            {
                await Network.SelectAsync(rule.Group!, rule.Selection!, token);
                state = await Network.ReadAsync(token);
                check = NetworkLaunchPolicy.Check(rule, state);
            }
            token.ThrowIfCancellationRequested();
            if (!ReferenceEquals(_launchCancellation, cancellation)) return;
            Network.SetState(state); _launchCheck = check;
            if (check.Status == NetworkCheckStatus.Satisfied && Session.Stage != LauncherStage.Hidden && !IsSettingsOpen && !IsApplicationSettingsOpen && !IsEditing)
                LaunchNow(item);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception)
        {
            if (ReferenceEquals(_launchCancellation, cancellation))
                _launchCheck = new(NetworkCheckStatus.Unknown, "代理操作失败，请检查连接、密钥及节点后重新检查。", "无法确认", NetworkLaunchPolicy.Describe(rule));
        }
        finally
        {
            if (ReferenceEquals(_launchCancellation, cancellation)) { _isCheckingNetwork = false; NotifyLaunchPrompt(); }
            else cancellation.Dispose();
        }
    }

    public void BypassNetworkOnce()
    {
        if (CanBypassNetwork && _pendingLaunch is { } item) LaunchNow(item);
    }

    public void CancelPendingLaunch()
    {
        CancelActivation();
        var cancellation = _launchCancellation;
        var wasChecking = _isCheckingNetwork;
        _launchCancellation = null; _pendingLaunch = null; _pendingRule = null; _launchCheck = null; _isCheckingNetwork = false;
        cancellation?.Cancel();
        if (!wasChecking) cancellation?.Dispose();
        NotifyLaunchPrompt();
    }

    private void NotifyLaunchPrompt()
    {
        NotifyHistory();
        foreach (var name in new[] { nameof(IsLaunchPromptOpen), nameof(IsSceneInteractive), nameof(CanEditLayout), nameof(IsCheckingNetwork),
            nameof(CanCheckNetwork), nameof(CanSwitchNetwork), nameof(CanBypassNetwork), nameof(LaunchApplicationName), nameof(LaunchMessage), nameof(LaunchCurrent), nameof(LaunchRequired) })
            OnPropertyChanged(name);
    }
}

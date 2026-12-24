using CommunityToolkit.Mvvm.ComponentModel;
using NebulaLauncher.Application.Contracts;
using NebulaLauncher.Application.Network;
using NebulaLauncher.Core.Models;

namespace NebulaLauncher.App.ViewModels;

public sealed record NetworkApplicationEntry(string Id, string Name, string Category, string Rule);
public sealed record NetworkConditionOption(NetworkConditionKind Kind, string Name);

public sealed class NetworkSettingsViewModel : ObservableObject
{
    private readonly INetworkEnvironment _environment;
    private readonly ISecretProtector? _secrets;
    private readonly Func<MihomoConnectionSettings, Task<bool>> _saveConnection;
    private readonly Func<string, AppNetworkRule?, Task<bool>> _saveRule;
    private IReadOnlyList<NetworkApplicationEntry> _applications = [];
    private Dictionary<string, AppNetworkRule?> _rules = [];
    private NetworkApplicationEntry? _selectedApplication;
    private string _search = "", _endpoint, _clientPath, _group = "", _selection = "", _status = "连接后可从实际代理组中选择节点。";
    private bool _busy, _allowBypass;
    private NetworkConditionKind _condition;
    private NetworkEnvironmentState? _state;

    public NetworkSettingsViewModel(MihomoConnectionSettings connection, INetworkEnvironment environment, ISecretProtector? secrets,
        Func<MihomoConnectionSettings, Task<bool>> saveConnection, Func<string, AppNetworkRule?, Task<bool>> saveRule)
    {
        Connection = connection; _endpoint = connection.Endpoint; _clientPath = connection.ClientPath;
        _environment = environment; _secrets = secrets; _saveConnection = saveConnection; _saveRule = saveRule;
    }

    public MihomoConnectionSettings Connection { get; private set; }
    public bool IsBusy { get => _busy; private set { if (SetProperty(ref _busy, value)) OnPropertyChanged(nameof(CanOperate)); } }
    public bool CanOperate => !IsBusy;
    public string Endpoint { get => _endpoint; set => SetProperty(ref _endpoint, value); }
    public string ClientPath { get => _clientPath; set => SetProperty(ref _clientPath, value); }
    public string SecretHint => Connection.ProtectedSecret.Length > 0 ? "已保存密钥；留空保留原值。" : "未保存密钥；填写 Verge 中的控制密钥。";
    public string Status { get => _status; set => SetProperty(ref _status, value); }
    public string Search { get => _search; set { if (SetProperty(ref _search, value)) OnPropertyChanged(nameof(Applications)); } }
    public IReadOnlyList<NetworkApplicationEntry> Applications => _applications.Where(a => a.Name.Contains(Search, StringComparison.OrdinalIgnoreCase) ||
        a.Category.Contains(Search, StringComparison.OrdinalIgnoreCase)).ToArray();
    public NetworkApplicationEntry? SelectedApplication
    {
        get => _selectedApplication;
        set
        {
            if (!SetProperty(ref _selectedApplication, value)) return;
            var rule = value is null ? null : _rules.GetValueOrDefault(value.Id);
            _condition = rule?.Kind ?? NetworkConditionKind.None; _group = rule?.Group ?? "";
            _selection = rule?.Selection ?? ""; _allowBypass = rule?.AllowBypass ?? false;
            OnPropertyChanged(nameof(Condition)); OnPropertyChanged(nameof(IsProxyCondition)); OnPropertyChanged(nameof(SelectedGroup));
            OnPropertyChanged(nameof(SelectedSelection)); OnPropertyChanged(nameof(AllowBypass)); OnPropertyChanged(nameof(Groups)); OnPropertyChanged(nameof(Selections));
        }
    }
    public IReadOnlyList<NetworkConditionOption> Conditions { get; } = [new(NetworkConditionKind.None, "不限制网络"),
        new(NetworkConditionKind.ProxyOff, "关闭系统代理和 TUN"), new(NetworkConditionKind.SelectedProxy, "要求代理组选择指定节点")];
    public NetworkConditionKind Condition { get => _condition; set { if (SetProperty(ref _condition, value)) OnPropertyChanged(nameof(IsProxyCondition)); } }
    public bool IsProxyCondition => Condition == NetworkConditionKind.SelectedProxy;
    public bool AllowBypass { get => _allowBypass; set => SetProperty(ref _allowBypass, value); }
    public string SelectedGroup
    {
        get => _group;
        set { if (SetProperty(ref _group, value ?? "")) { _selection = ""; OnPropertyChanged(nameof(Selections)); OnPropertyChanged(nameof(SelectedSelection)); } }
    }
    public string SelectedSelection { get => _selection; set => SetProperty(ref _selection, value ?? ""); }
    public IReadOnlyList<string> Groups => (_state?.Groups.Where(g => g.CanSelect).Select(g => g.Name) ?? [])
        .Concat(_group.Length > 0 ? [_group] : []).Distinct(StringComparer.Ordinal).ToArray();
    public IReadOnlyList<string> Selections => (_state?.Groups.FirstOrDefault(g => g.Name == SelectedGroup)?.Members ?? [])
        .Concat(_selection.Length > 0 ? [_selection] : []).Distinct(StringComparer.Ordinal).ToArray();

    public void SetApplications(IReadOnlyList<NetworkApplicationEntry> applications, Dictionary<string, AppNetworkRule?> rules)
    {
        var selectedId = SelectedApplication?.Id;
        _applications = applications; _rules = rules;
        OnPropertyChanged(nameof(Applications));
        SelectedApplication = applications.FirstOrDefault(a => a.Id == selectedId);
    }

    public void SetState(NetworkEnvironmentState state)
    {
        _state = state;
        static string Flag(bool? value) => value is true ? "开启" : value is false ? "关闭" : "未知";
        Status = state.Error ?? $"已连接 Mihomo {state.Version} · 模式：{state.Mode}\n系统代理：{Flag(state.SystemProxyEnabled)} · TUN：{Flag(state.TunEnabled)}";
        OnPropertyChanged(nameof(Groups)); OnPropertyChanged(nameof(Selections));
    }

    public async Task<bool> SaveConnectionAsync(string newSecret, bool clearSecret)
    {
        if (IsBusy) return false;
        IsBusy = true;
        try
        {
            var connection = Connection with { Endpoint = Endpoint.Trim().TrimEnd('/'), ClientPath = ClientPath.Trim() };
            connection.ControllerUri();
            if (!clearSecret && newSecret.Any(char.IsControl)) throw new ArgumentException("控制密钥不能包含换行或控制字符。");
            if (clearSecret) connection = connection with { ProtectedSecret = "" };
            else if (newSecret.Length > 0) connection = connection with { ProtectedSecret = (_secrets ?? throw new InvalidOperationException()).Protect(newSecret) };
            if (!await _saveConnection(connection)) { Status = "连接设置未保存，已保留原配置。"; return false; }
            Connection = connection; Endpoint = connection.Endpoint; ClientPath = connection.ClientPath; _state = null;
            OnPropertyChanged(nameof(SecretHint)); OnPropertyChanged(nameof(Groups)); OnPropertyChanged(nameof(Selections));
            Status = "连接设置已保存，请测试连接并读取代理组。";
            return true;
        }
        catch (ArgumentException exception) { Status = exception.Message; return false; }
        catch (Exception) { Status = "连接或密钥未保存，请检查输入并重试。"; return false; }
        finally { IsBusy = false; }
    }

    public async Task RefreshAsync()
    {
        if (IsBusy) return;
        IsBusy = true; Status = "正在读取代理状态…";
        try { SetState(await ReadAsync(CancellationToken.None)); }
        catch (Exception) { SetState(new(null, null, null, [], "无法读取代理状态，请检查连接设置。")); }
        finally { IsBusy = false; }
    }

    public async Task<bool> SaveRuleAsync()
    {
        if (IsBusy || SelectedApplication is null) { Status = "请先选择一个应用。"; return false; }
        IsBusy = true;
        try
        {
            var id = SelectedApplication.Id;
            var rule = (_rules.GetValueOrDefault(id) ?? new AppNetworkRule()) with
            { Kind = Condition, Group = SelectedGroup, Selection = SelectedSelection, AllowBypass = AllowBypass };
            rule.Validate();
            if (IsProxyCondition && (_state?.Error is not null || _state?.Groups.FirstOrDefault(g => g.Name == SelectedGroup && g.CanSelect) is not { } group ||
                !group.Members.Contains(SelectedSelection, StringComparer.Ordinal)))
            { Status = "请先在网络与代理中测试连接，再选择实际存在的代理组和节点。"; return false; }
            if (!await _saveRule(id, Condition == NetworkConditionKind.None ? null : rule))
            { Status = "启动条件未保存，已保留原规则。"; return false; }
            Status = "启动条件已保存。";
            return true;
        }
        catch (ArgumentException exception) { Status = exception.Message; return false; }
        catch (Exception) { Status = "启动条件未保存，请重试。"; return false; }
        finally { IsBusy = false; }
    }

    public Task<NetworkEnvironmentState> ReadAsync(CancellationToken cancellationToken) => _environment.ReadAsync(Connection, cancellationToken);
    public Task SelectAsync(string group, string selection, CancellationToken cancellationToken) => _environment.SelectAsync(Connection, group, selection, cancellationToken);
}

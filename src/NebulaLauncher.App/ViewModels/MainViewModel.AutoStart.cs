using NebulaLauncher.Application.Contracts;

namespace NebulaLauncher.App.ViewModels;

public sealed partial class MainViewModel
{
    private AutoStartState _autoStartState = new(false, false, false, "演示模式未连接登录自启动服务。");
    private bool _autoStartEnabled;
    public IAutoStartController? AutoStartController { get; set; }
    public bool AutoStartEnabled { get => _autoStartEnabled; set => SetProperty(ref _autoStartEnabled, value); }
    public string AutoStartStatus => _autoStartState.Message;
    public string AutoStartLocation
    {
        get
        {
            var command = _autoStartState.Command;
            if (command?.StartsWith('"') != true) return "";
            var end = command.IndexOf('"', 1);
            return end > 1 ? "登记的程序：" + command[1..end] : "";
        }
    }
    public bool CanApplyAutoStart => IsSettingsOpen && !_isSavingLayout && AutoStartController is not null && _autoStartState.CanConfigure;

    public void SetAutoStartUnavailable(string message) { _autoStartState = new(false, false, false, message); NotifyAutoStart(); }

    private void ReadAutoStart()
    {
        if (AutoStartController is not null)
        {
            try { _autoStartState = AutoStartController.Read(); }
            catch (Exception exception) { _autoStartState = new(false, false, false, "无法读取登录自启动：" + exception.Message); }
        }
        AutoStartEnabled = _autoStartState.Enabled; NotifyAutoStart();
    }

    public async Task<bool> ApplyAutoStartAsync()
    {
        if (!CanApplyAutoStart) return false;
        var enabled = AutoStartEnabled; _isSavingLayout = true; NotifySavingLayout();
        try
        {
            _autoStartState = await AutoStartController!.SetEnabledAsync(enabled, _autoStartState, CancellationToken.None); return true;
        }
        catch (Exception exception)
        {
            var message = "未保存登录自启动：" + exception.Message;
            try { _autoStartState = AutoStartController!.Read() with { Message = message }; }
            catch (Exception) { _autoStartState = _autoStartState with { Message = message, CanConfigure = false }; }
            return false;
        }
        finally { AutoStartEnabled = _autoStartState.Enabled; _isSavingLayout = false; NotifySavingLayout(); NotifyAutoStart(); }
    }

    private void NotifyAutoStart()
    { foreach (var name in new[] { nameof(CanApplyAutoStart), nameof(AutoStartStatus), nameof(AutoStartLocation) }) OnPropertyChanged(name); }
}

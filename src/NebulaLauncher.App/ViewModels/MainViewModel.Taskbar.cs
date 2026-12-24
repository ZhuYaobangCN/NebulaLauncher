using NebulaLauncher.Application.Contracts;

namespace NebulaLauncher.App.ViewModels;

public sealed partial class MainViewModel
{
    private TaskbarPinResult _taskbarPinResult = new(TaskbarPinState.ManualRequired, "演示模式不修改任务栏或创建系统入口。");
    private CancellationTokenSource? _taskbarEditorCancellation;
    private long _taskbarEditorGeneration;
    private bool _taskbarSettingsOpen;
    private bool _taskbarReading;
    private bool _taskbarBusy;
    public ITaskbarPinning? TaskbarPinning { get; set; }
    public string TaskbarPinStatus => _taskbarPinResult.Message;
    public string TaskbarPinActionLabel => _taskbarPinResult.State == TaskbarPinState.Pinned ? "已固定到任务栏" : "固定到任务栏";
    public bool CanConfigureTaskbar => IsSettingsOpen && !_isSavingLayout && !_taskbarBusy && !_taskbarReading && TaskbarPinning is not null;
    public bool CanRequestTaskbarPin => CanConfigureTaskbar && _taskbarPinResult.State != TaskbarPinState.Pinned;
    internal long TaskbarEditorToken => _taskbarEditorGeneration;
    internal bool IsTaskbarEditorCurrent(long token) => token == _taskbarEditorGeneration && IsSettingsOpen && Session.Stage != Core.Interaction.LauncherStage.Hidden;

    private void ReadTaskbarPinning()
    {
        var opening = !_taskbarSettingsOpen;
        NotifyTaskbarPinning();
        if (opening && TaskbarPinning is not null) _ = RefreshTaskbarPinStatusAsync();
    }

    private async Task RefreshTaskbarPinStatusAsync()
    {
        var service = TaskbarPinning;
        if (service is null || _taskbarEditorCancellation is null) return;
        var generation = TaskbarEditorToken;
        var token = _taskbarEditorCancellation.Token;
        _taskbarReading = true;
        NotifyTaskbarPinning();
        try
        {
            var result = await service.GetStatusAsync(token);
            if (IsTaskbarEditorCurrent(generation) && !token.IsCancellationRequested) _taskbarPinResult = result;
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception exception)
        { if (IsTaskbarEditorCurrent(generation)) _taskbarPinResult = new(TaskbarPinState.Failed, "无法检查任务栏：" + exception.Message); }
        finally
        { if (IsTaskbarEditorCurrent(generation)) { _taskbarReading = false; NotifyTaskbarPinning(); } }
    }

    public Task<TaskbarPinResult?> RequestTaskbarPinAsync() => RunTaskbarActionAsync(manual: false);
    public Task<TaskbarPinResult?> CreateTaskbarEntryAsync() => RunTaskbarActionAsync(manual: true);

    private async Task<TaskbarPinResult?> RunTaskbarActionAsync(bool manual)
    {
        if (!(manual ? CanConfigureTaskbar : CanRequestTaskbarPin) || _taskbarEditorCancellation is null) return null;
        var service = TaskbarPinning!;
        var generation = TaskbarEditorToken;
        var token = _taskbarEditorCancellation.Token;
        _taskbarBusy = true; _isSavingLayout = true; NotifySavingLayout();
        try
        {
            var result = manual ? await service.CreateManualEntryAsync(token) : await service.RequestPinAsync(token);
            if (!IsTaskbarEditorCurrent(generation) || token.IsCancellationRequested) return null;
            _taskbarPinResult = result;
            return result;
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { return null; }
        catch (Exception exception)
        {
            if (!IsTaskbarEditorCurrent(generation)) return null;
            return _taskbarPinResult = new(TaskbarPinState.Failed, "任务栏操作未完成：" + exception.Message);
        }
        finally { _taskbarBusy = false; _isSavingLayout = false; NotifySavingLayout(); }
    }

    public void SetTaskbarUnavailable(string message)
    { _taskbarPinResult = new(TaskbarPinState.Failed, message); NotifyTaskbarPinning(); }

    private void NotifyTaskbarPinning()
    {
        if (_taskbarSettingsOpen != IsSettingsOpen)
        {
            _taskbarSettingsOpen = IsSettingsOpen;
            _taskbarEditorGeneration++;
            _taskbarEditorCancellation?.Cancel();
            _taskbarEditorCancellation?.Dispose();
            _taskbarEditorCancellation = IsSettingsOpen ? new() : null;
            _taskbarReading = false;
        }
        foreach (var name in new[] { nameof(CanConfigureTaskbar), nameof(CanRequestTaskbarPin), nameof(TaskbarPinStatus), nameof(TaskbarPinActionLabel) }) OnPropertyChanged(name);
    }
}

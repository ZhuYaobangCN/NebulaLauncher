using System.Runtime.InteropServices;
using NebulaLauncher.Application.Contracts;

namespace NebulaLauncher.Infrastructure.Windows.Shell;

public interface ITaskbarManagerSession : IDisposable
{
    bool IsSupported { get; }
    bool IsPinningAllowed { get; }
    Task<bool> IsCurrentAppPinnedAsync(CancellationToken cancellationToken);
    Task<bool> RequestPinCurrentAppAsync(CancellationToken cancellationToken);
}

public interface ITaskbarEntryStore
{
    Task<string> EnsureEntryAsync(CancellationToken cancellationToken);
}

/// <summary>Does not open Explorer or silently continue after a declined Windows confirmation.</summary>
public sealed class WindowsTaskbarPinning : ITaskbarPinning
{
    private readonly Func<ITaskbarManagerSession?> _managerFactory;
    private readonly ITaskbarEntryStore _entries;

    public WindowsTaskbarPinning(string executablePath, string dataRoot, ShellStaWorker worker,
        Func<ITaskbarManagerSession?>? managerFactory = null, ITaskbarEntryStore? entries = null)
    {
        _entries = entries ?? new WindowsTaskbarEntryStore(executablePath, dataRoot, worker);
        _managerFactory = managerFactory ?? WindowsTaskbarManagerSession.TryCreate;
    }

    public async Task<TaskbarPinResult> GetStatusAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        try
        {
            using var manager = _managerFactory();
            if (manager is null || !manager.IsSupported) return ManualRequired();
            if (await manager.IsCurrentAppPinnedAsync(cancellationToken))
                return new(TaskbarPinState.Pinned, "已固定到任务栏。取消固定请使用任务栏右键菜单。");
            return manager.IsPinningAllowed
                ? new(TaskbarPinState.Ready, "点击固定后，由 Windows 显示确认；你可以取消。")
                : ManualRequired();
        }
        catch (Exception exception) when (IsPlatformFailure(exception)) { return ManualRequired(); }
    }

    public async Task<TaskbarPinResult> RequestPinAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        string? entry = null;
        try
        {
            // Start-menu registration is required even for an unpackaged desktop application.
            entry = await _entries.EnsureEntryAsync(cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            using var manager = _managerFactory();
            if (manager is null || !manager.IsSupported) return ManualRequired(entry);
            if (await manager.IsCurrentAppPinnedAsync(cancellationToken))
                return new(TaskbarPinState.Pinned, "已固定到任务栏。取消固定请使用任务栏右键菜单。", entry);
            cancellationToken.ThrowIfCancellationRequested();
            if (!manager.IsPinningAllowed) return ManualRequired(entry);
            var accepted = await manager.RequestPinCurrentAppAsync(cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            if (!accepted) return new(TaskbarPinState.Declined, "未固定；Windows 确认已取消或未接受。", entry);
            // The API's acceptance is followed by a read: never treat a prepared link as a pin.
            return await manager.IsCurrentAppPinnedAsync(cancellationToken)
                ? new(TaskbarPinState.Pinned, "已固定到任务栏。", entry)
                : new(TaskbarPinState.Ready, "Windows 已接受请求，尚未确认固定状态；可稍后重新检查。", entry);
        }
        catch (Exception exception) when (IsPlatformFailure(exception))
        {
            return entry is null
                ? new(TaskbarPinState.Failed, "无法准备启动器入口；现有文件已保留，请检查程序路径或目录权限。")
                : ManualRequired(entry);
        }
    }

    public async Task<TaskbarPinResult> CreateManualEntryAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            var entry = await _entries.EnsureEntryAsync(cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            return new(TaskbarPinState.ManualRequired,
                "已准备独立启动入口。右键入口，选择“显示更多选项 → 固定到任务栏”；也可从开始菜单搜索 Nebula Launcher 后右键固定。", entry);
        }
        catch (Exception exception) when (IsPlatformFailure(exception))
        {
            return new(TaskbarPinState.Failed, "无法准备启动器入口；现有文件已保留，请检查程序路径或目录权限。");
        }
    }

    private static TaskbarPinResult ManualRequired(string? entry = null) => new(TaskbarPinState.ManualRequired,
        "此 Windows 版本或系统策略不允许应用直接请求固定。点击“手动固定”准备入口，再使用 Windows 右键菜单固定。", entry);
    private static bool IsPlatformFailure(Exception exception) => exception is COMException or IOException or InvalidDataException or
        UnauthorizedAccessException or ArgumentException or InvalidOperationException or NotSupportedException or
        DllNotFoundException or EntryPointNotFoundException or TimeoutException;
}

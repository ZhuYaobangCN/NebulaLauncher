namespace NebulaLauncher.Infrastructure.Windows.Maintenance;

public sealed record InstallationProcess(int ProcessId, long CreationTime, string ExecutablePath, string OwnerSid, int SessionId);
public sealed record InstallationProcessSnapshot(IReadOnlyList<InstallationProcess> Processes, bool IsComplete, IReadOnlyList<string> Warnings);
public sealed record MaintenanceProcessResult(bool Success, IReadOnlyList<string> Warnings);

/// <summary>Read-only process inspection and fixed normal-exit requests; there is deliberately no kill API.</summary>
public interface IInstallationProcesses
{
    string CurrentUserSid { get; }
    int CurrentSessionId { get; }
    InstallationProcessSnapshot Snapshot(string executablePath);
    Task<bool> RequestShutdownAsync(InstallationProcess process, TimeSpan timeout, CancellationToken cancellationToken);
    Task WaitForExitAsync(InstallationProcess process, CancellationToken cancellationToken);
}

public sealed class MaintenanceProcessCoordinator(IInstallationProcesses processes)
{
    public MaintenanceProcessResult CheckEmpty(string executablePath)
    {
        var path = Normalize(executablePath);
        var snapshot = processes.Snapshot(path);
        if (!snapshot.IsComplete) return new(false, snapshot.Warnings.Count == 0 ? ["无法完整核对运行实例，已停止维护。"] : snapshot.Warnings);
        return snapshot.Processes.Count == 0 ? new(true, []) : new(false, ["该安装仍有运行实例；尚未开始覆盖或删除文件。"]);
    }

    public async Task<MaintenanceProcessResult> PrepareAsync(string executablePath, CancellationToken cancellationToken = default,
        TimeSpan? timeout = null)
    {
        var path = Normalize(executablePath);
        var duration = timeout ?? TimeSpan.FromSeconds(30);
        if (duration <= TimeSpan.Zero || duration > TimeSpan.FromSeconds(30)) throw new ArgumentOutOfRangeException(nameof(timeout));
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(duration);
        var clock = System.Diagnostics.Stopwatch.StartNew();
        var initial = processes.Snapshot(path);
        var rejected = RejectUnsafe(initial);
        if (rejected is not null) return rejected;
        var identities = initial.Processes.Select(p => (p.ProcessId, p.CreationTime)).ToHashSet();
        try
        {
            var snapshot = initial;
            while (snapshot.Processes.Count > 0)
            {
                deadline.Token.ThrowIfCancellationRequested();
                rejected = RejectUnsafe(snapshot);
                if (rejected is not null) return rejected;
                if (snapshot.Processes.Any(p => !identities.Contains((p.ProcessId, p.CreationTime))))
                    return new(false, ["维护期间出现了新的启动器实例，已停止操作；请退出后重试。"]);
                var process = snapshot.Processes[0];
                var remaining = duration - clock.Elapsed;
                if (remaining <= TimeSpan.Zero) throw new OperationCanceledException(deadline.Token);
                var prepared = await processes.RequestShutdownAsync(process, remaining, deadline.Token).WaitAsync(deadline.Token);
                if (prepared)
                {
                    // ACK is not proof of released hooks, file handles or completed exit.
                    await processes.WaitForExitAsync(process, deadline.Token).WaitAsync(deadline.Token);
                }
                else
                {
                    // Initialization or pending save can reject a request; keep any
                    // retry within the original total deadline and never force-stop.
                    await Task.Delay(TimeSpan.FromMilliseconds(100), deadline.Token);
                }
                snapshot = processes.Snapshot(path);
                rejected = RejectUnsafe(snapshot);
                if (rejected is not null) return rejected;
            }
            deadline.Token.ThrowIfCancellationRequested();
            return CheckEmpty(path);
        }
        catch (OperationCanceledException)
        { return new(false, [cancellationToken.IsCancellationRequested ? "维护已取消，未确认全部实例退出。" : "等待正常退出超时，未覆盖或删除程序；请退出启动器后重试。"]); }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidOperationException or System.ComponentModel.Win32Exception)
        { return new(false, ["无法确认启动器正常退出，已停止维护：" + exception.Message]); }
    }

    private MaintenanceProcessResult? RejectUnsafe(InstallationProcessSnapshot snapshot)
    {
        if (!snapshot.IsComplete) return new(false, snapshot.Warnings.Count == 0 ? ["无法完整核对运行实例，已停止维护。"] : snapshot.Warnings);
        if (snapshot.Processes.Any(p => p.SessionId != processes.CurrentSessionId ||
            !string.Equals(p.OwnerSid, processes.CurrentUserSid, StringComparison.Ordinal)))
            return new(false, ["该安装在其他用户或会话中仍在运行；请由其正常退出后重试。"]);
        return null;
    }

    private static string Normalize(string executablePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(executablePath);
        if (!Path.IsPathFullyQualified(executablePath)) throw new ArgumentException("An absolute executable path is required.", nameof(executablePath));
        var path = Path.GetFullPath(executablePath);
        if (!string.Equals(Path.GetFileName(path), "NebulaLauncher.App.exe", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("Maintenance only accepts the launcher executable.", nameof(executablePath));
        return path;
    }
}

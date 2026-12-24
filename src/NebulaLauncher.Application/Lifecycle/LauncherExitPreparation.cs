namespace NebulaLauncher.Application.Lifecycle;

/// <summary>Normal exit policy. Native resources and persistence are supplied by the composition root.</summary>
public sealed class LauncherExitPreparation(Func<bool> canBegin, Action pause,
    Action releaseInput, Func<CancellationToken, Task> drainPersistence,
    Func<bool> restoreDisplay, Action resume, Action<string> report)
{
    private bool _preparing;
    public bool IsPrepared { get; private set; }

    public async Task<bool> PrepareAsync(CancellationToken cancellationToken = default)
    {
        if (IsPrepared) return true;
        if (_preparing || !canBegin() || cancellationToken.IsCancellationRequested) return false;
        _preparing = true;
        var paused = false;
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            paused = true; pause();
            // Release interception before any potentially slow save, without ending
            // the application's lifetime until all preparation has succeeded.
            releaseInput();
            await drainPersistence(cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            if (!restoreDisplay()) throw new InvalidOperationException("屏幕方向未能恢复，请恢复后重试。");
            cancellationToken.ThrowIfCancellationRequested();
            IsPrepared = true;
            return true;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        { report("正常退出准备已取消，安装维护未获确认。"); return false; }
        catch (Exception exception)
        { report("正常退出准备未完成：" + exception.Message); return false; }
        finally
        {
            _preparing = false;
            if (paused && !IsPrepared) resume();
        }
    }
}

namespace NebulaLauncher.Infrastructure.Windows.Interop;

// Sample high-frequency activity; never store a key, pointer position or input history.
public sealed class ScreenLockActivityGate
{
    private long _lastReported = long.MinValue;
    public void Reset() => Interlocked.Exchange(ref _lastReported, long.MinValue);
    public bool TryReport(long monotonicMilliseconds)
    {
        while (true)
        {
            var previous = Interlocked.Read(ref _lastReported);
            if (previous != long.MinValue && monotonicMilliseconds - previous < 80) return false;
            if (Interlocked.CompareExchange(ref _lastReported, monotonicMilliseconds, previous) == previous) return true;
        }
    }
}

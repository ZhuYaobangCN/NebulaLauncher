namespace NebulaLauncher.Infrastructure.Windows.Interop;

public enum ScreenLockInputTimeout { None, HeartbeatLost, ReleaseDrainExpired }

// Pure monotonic-time decisions. A native timer wakes the pump even without input messages.
public static class ScreenLockInputTimeoutPolicy
{
    public const long HeartbeatTimeoutMilliseconds = 10000;
    public const long ReleaseDrainTimeoutMilliseconds = 2000;

    public static ScreenLockInputTimeout Evaluate(long now, long lastHeartbeat, long releaseStarted,
        bool active, bool draining)
    {
        if (draining && now - releaseStarted >= ReleaseDrainTimeoutMilliseconds)
            return ScreenLockInputTimeout.ReleaseDrainExpired;
        if ((active || draining) && now - lastHeartbeat >= HeartbeatTimeoutMilliseconds)
            return ScreenLockInputTimeout.HeartbeatLost;
        return ScreenLockInputTimeout.None;
    }
}

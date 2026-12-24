namespace NebulaLauncher.Application.Contracts;

// Capture at the event source before deferred delivery; no input contents belong here.
public readonly record struct ScreenLockDiagnosticOrigin(DateTime TimestampUtc, long StopwatchTimestamp, int ManagedThreadId);

// Lifecycle information only: callers must never pass keys, credentials, proxy data or user input.
public interface IScreenLockDiagnostics
{
    void Record(string eventName, string? reason = null, long? generation = null, bool? success = null, int? error = null,
        ScreenLockDiagnosticOrigin? origin = null);
}

public static class ScreenLockDiagnosticExtensions
{
    // Diagnostics must not prevent input release, including with a failing or disposed writer.
    public static void RecordSafely(this IScreenLockDiagnostics? diagnostics, string eventName, string? reason = null,
        long? generation = null, bool? success = null, int? error = null, ScreenLockDiagnosticOrigin? origin = null)
    {
        try { diagnostics?.Record(eventName, reason, generation, success, error, origin); }
        catch (Exception) { }
    }
}

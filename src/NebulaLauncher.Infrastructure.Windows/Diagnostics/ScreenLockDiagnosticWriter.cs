using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading.Channels;
using NebulaLauncher.Application.Contracts;

namespace NebulaLauncher.Infrastructure.Windows.Diagnostics;

/// <summary>Best-effort lifecycle diagnostics. Record never performs filesystem work or waits for a writer.</summary>
public sealed class ScreenLockDiagnosticWriter : IScreenLockDiagnostics, IDisposable
{
    public const int MaximumSegmentBytes = 1024 * 1024;
    public const int MaximumRunSegments = 4;
    public const int RetainedHistoricalSegments = 20;
    private const int QueueCapacity = 256;
    private static readonly Regex OwnedFileName = new(
        @"\Ascreen-lock-v1-\d{8}T\d{9}Z-\d+-[0-9a-f]{32}-0[1-4]\.jsonl\z",
        RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);
    private static readonly JsonSerializerOptions JsonOptions = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };
    private readonly Channel<DiagnosticEvent> _events = Channel.CreateBounded<DiagnosticEvent>(new BoundedChannelOptions(QueueCapacity)
    {
        SingleReader = true,
        SingleWriter = false,
        FullMode = BoundedChannelFullMode.Wait,
        AllowSynchronousContinuations = false
    });
    private readonly long _started = Stopwatch.GetTimestamp();
    private readonly string _buildIdentity;
    private readonly string _executablePath;
    private readonly string _runName;
    private readonly Task _writer;
    private long _sequence;
    private long _dropped;
    private int _disposed;

    public ScreenLockDiagnosticWriter(string dataRoot, string buildIdentity, string executablePath)
    {
        LogDirectory = Path.Combine(dataRoot, "logs");
        _buildIdentity = Limit(buildIdentity, 256);
        _executablePath = Limit(executablePath, 4096);
        _runName = "screen-lock-v1-" + DateTime.UtcNow.ToString("yyyyMMdd'T'HHmmssfff'Z'", CultureInfo.InvariantCulture)
            + "-" + Environment.ProcessId.ToString(CultureInfo.InvariantCulture) + "-" + Guid.NewGuid().ToString("N");
        Record("process-start", "diagnostics-created");
        _writer = Task.Run(PersistAsync);
    }

    public string LogDirectory { get; }

    public void Record(string eventName, string? reason = null, long? generation = null, bool? success = null, int? error = null,
        ScreenLockDiagnosticOrigin? origin = null)
    {
        if (Volatile.Read(ref _disposed) != 0) return;
        var entry = CreateEvent(eventName, reason, generation, success, error, origin);
        if (!_events.Writer.TryWrite(entry)) Interlocked.Increment(ref _dropped);
    }

    private DiagnosticEvent CreateEvent(string eventName, string? reason = null, long? generation = null, bool? success = null, int? error = null,
        ScreenLockDiagnosticOrigin? origin = null)
        => new(origin?.TimestampUtc ?? DateTime.UtcNow,
            Stopwatch.GetElapsedTime(_started, origin?.StopwatchTimestamp ?? Stopwatch.GetTimestamp()).TotalMilliseconds, Environment.ProcessId,
            origin?.ManagedThreadId ?? Environment.CurrentManagedThreadId, _buildIdentity, _executablePath, Interlocked.Increment(ref _sequence),
            Limit(eventName, 96), reason is null ? null : Limit(reason, 1024), generation, success, error);

    private async Task PersistAsync()
    {
        FileStream? stream = null;
        var segment = 0;
        long bytesWritten = 0;
        try
        {
            Directory.CreateDirectory(LogDirectory);
            PruneHistoricalFiles();
            await foreach (var entry in _events.Reader.ReadAllAsync().ConfigureAwait(false))
            {
                await ReportDroppedAsync().ConfigureAwait(false);
                await WriteAsync(entry).ConfigureAwait(false);
            }
            await ReportDroppedAsync().ConfigureAwait(false);
            if (Volatile.Read(ref _disposed) != 0)
                await WriteAsync(CreateEvent("process-stop", "diagnostics-disposed")).ConfigureAwait(false);
        }
        catch (Exception)
        {
            // Failing storage must neither delay input release nor become an application failure.
            _events.Writer.TryComplete();
        }
        finally
        {
            if (stream is not null)
            {
                try { await stream.DisposeAsync().ConfigureAwait(false); }
                catch (Exception) { }
            }
        }

        async Task ReportDroppedAsync()
        {
            var dropped = Interlocked.Exchange(ref _dropped, 0);
            if (dropped > 0)
                await WriteAsync(CreateEvent("diagnostics-queue-drop", dropped.ToString(CultureInfo.InvariantCulture))).ConfigureAwait(false);
        }

        async Task WriteAsync(DiagnosticEvent entry)
        {
            var line = JsonSerializer.SerializeToUtf8Bytes(entry, JsonOptions);
            if (stream is null || bytesWritten + line.Length + 1 > MaximumSegmentBytes)
            {
                if (stream is not null) await stream.DisposeAsync().ConfigureAwait(false);
                segment = segment % MaximumRunSegments + 1;
                var path = Path.Combine(LogDirectory, _runName + "-" + segment.ToString("D2", CultureInfo.InvariantCulture) + ".jsonl");
                // Only this run's unguessable exact path is reused when the bounded ring wraps.
                stream = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.Read,
                    4096, FileOptions.Asynchronous | FileOptions.SequentialScan);
                bytesWritten = 0;
            }
            await stream.WriteAsync(line).ConfigureAwait(false);
            await stream.WriteAsync("\n"u8.ToArray()).ConfigureAwait(false);
            await stream.FlushAsync().ConfigureAwait(false);
            bytesWritten += line.Length + 1;
        }
    }

    private void PruneHistoricalFiles()
    {
        try
        {
            var oldFiles = Directory.EnumerateFiles(LogDirectory, "screen-lock-v1-*.jsonl", SearchOption.TopDirectoryOnly)
                .Where(path => OwnedFileName.IsMatch(Path.GetFileName(path)))
                .Where(path => !Path.GetFileName(path).StartsWith(_runName + "-", StringComparison.Ordinal))
                .Select(path => new FileInfo(path))
                .Where(file => (file.Attributes & FileAttributes.ReparsePoint) == 0)
                .OrderByDescending(file => file.LastWriteTimeUtc)
                .Skip(RetainedHistoricalSegments);
            foreach (var file in oldFiles)
            {
                try { file.Delete(); }
                catch (Exception) { } // Active writers deny deletion; retention is best effort.
            }
        }
        catch (Exception) { }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        _events.Writer.TryComplete();
        try { _writer.Wait(TimeSpan.FromSeconds(2)); }
        catch (Exception) { }
    }

    private static string Limit(string value, int maximum) => value.Length <= maximum ? value : value[..maximum];

    private sealed record DiagnosticEvent(DateTime TimestampUtc, double ElapsedMilliseconds, int Pid, int ThreadId,
        string BuildIdentity, string ExecutablePath, long Sequence, string Event, string? Reason,
        long? Generation, bool? Success, int? Error);
}

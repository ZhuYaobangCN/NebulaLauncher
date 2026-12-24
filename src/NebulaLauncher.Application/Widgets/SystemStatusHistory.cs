namespace NebulaLauncher.Application.Widgets;

public sealed record SystemStatusHistoryPoint(DateTimeOffset Timestamp, SystemStatusSnapshot Snapshot);

public sealed record SystemStatusHistoryView(DateTimeOffset End, TimeSpan Duration,
    IReadOnlyList<SystemStatusHistoryPoint> Points, double NetworkScaleBytesPerSecond);

/// <summary>A bounded, transient time window. Unknown samples break curves instead of becoming zeros.</summary>
public sealed class SystemStatusHistory
{
    public const int Capacity = 61;
    public static readonly TimeSpan Window = TimeSpan.FromSeconds(60);
    public static readonly TimeSpan MaximumSampleGap = TimeSpan.FromSeconds(3);
    private readonly List<SystemStatusHistoryPoint> _points = [];
    private readonly object _gate = new();

    public void Add(SystemStatusSnapshot snapshot, DateTimeOffset timestamp)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        lock (_gate)
        {
            PrepareTime(timestamp);
            if (_points.LastOrDefault() is { } previous && previous.Snapshot != SystemStatusSnapshot.Empty &&
                timestamp - previous.Timestamp > MaximumSampleGap)
                _points.Add(new(timestamp, SystemStatusSnapshot.Empty));
            var normalized = Normalize(snapshot);
            // Keep an explicit break even if an immediate restart delivers its next read in the same tick.
            if (_points.LastOrDefault() is { } last && last.Timestamp == timestamp &&
                (last.Snapshot != SystemStatusSnapshot.Empty || normalized == SystemStatusSnapshot.Empty))
                _points[^1] = new(timestamp, normalized);
            else _points.Add(new(timestamp, normalized));
            Trim(timestamp);
        }
    }

    public void Pause(DateTimeOffset timestamp)
    {
        lock (_gate)
        {
            PrepareTime(timestamp);
            if (_points.LastOrDefault() is { Snapshot: var sample } && sample == SystemStatusSnapshot.Empty)
                _points[^1] = new(timestamp, SystemStatusSnapshot.Empty);
            else _points.Add(new(timestamp, SystemStatusSnapshot.Empty));
            Trim(timestamp);
        }
    }

    public SystemStatusHistoryView Snapshot(DateTimeOffset now)
    {
        lock (_gate)
        {
            PrepareTime(now);
            Trim(now);
            var points = Array.AsReadOnly(_points.ToArray());
            var maximumRate = 0d;
            foreach (var point in points)
            {
                maximumRate = Math.Max(maximumRate, point.Snapshot.UploadBytesPerSecond ?? 0);
                maximumRate = Math.Max(maximumRate, point.Snapshot.DownloadBytesPerSecond ?? 0);
            }
            var scale = 1024d;
            while (scale < maximumRate) scale *= 2;
            return new(now, Window, points, scale);
        }
    }

    private void PrepareTime(DateTimeOffset timestamp)
    {
        // The host supplies the clock. A wall-clock correction must not leave future samples in the graph.
        if (_points.LastOrDefault() is { } latest && timestamp < latest.Timestamp) _points.Clear();
    }

    private void Trim(DateTimeOffset now)
    {
        var cutoff = now - Window;
        _points.RemoveAll(point => point.Timestamp < cutoff);
        if (_points.Count > Capacity) _points.RemoveRange(0, _points.Count - Capacity);
    }

    private static SystemStatusSnapshot Normalize(SystemStatusSnapshot sample)
    {
        static double? Number(double? value, double maximum) => value is { } number && double.IsFinite(number) &&
            number >= 0 && number <= maximum ? number : null;
        var memoryValid = sample.MemoryTotalBytes is > 0 && sample.MemoryUsedBytes is { } used && used <= sample.MemoryTotalBytes;
        return new(Number(sample.CpuPercent, 100), memoryValid ? sample.MemoryUsedBytes : null,
            memoryValid ? sample.MemoryTotalBytes : null, Number(sample.UploadBytesPerSecond, 1e18),
            Number(sample.DownloadBytesPerSecond, 1e18));
    }
}

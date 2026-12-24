using NebulaLauncher.Application.Widgets;

namespace NebulaLauncher.Tests;

public sealed class SystemStatusHistoryTests
{
    private static readonly DateTimeOffset Start = new(2026, 10, 25, 8, 0, 0, TimeSpan.Zero);
    private static readonly SystemStatusSnapshot Sample = new(25, 8, 32, 256, 512);

    [Fact]
    public void SixtySecondWindowIncludesBothEndpointsWithoutGrowingUnbounded()
    {
        var history = new SystemStatusHistory();
        for (var second = 0; second <= 120; second++) history.Add(Sample, Start.AddSeconds(second));
        var view = history.Snapshot(Start.AddSeconds(120));
        Assert.Equal(SystemStatusHistory.Capacity, view.Points.Count);
        Assert.Equal(Start.AddSeconds(60), view.Points[0].Timestamp);
        Assert.Equal(Start.AddSeconds(120), view.Points[^1].Timestamp);
        Assert.Equal(TimeSpan.FromSeconds(60), view.Duration);
        Assert.Equal(Start.AddSeconds(120), view.End);
    }

    [Fact]
    public void DenseCallbacksStillHaveBoundedMemoryAndSnapshotCannotChangeExistingViews()
    {
        var history = new SystemStatusHistory(); history.Add(Sample, Start);
        var old = history.Snapshot(Start);
        for (var index = 1; index <= 1000; index++) history.Add(Sample, Start.AddMilliseconds(index));
        var current = history.Snapshot(Start.AddSeconds(1));
        Assert.Single(old.Points);
        Assert.Equal(SystemStatusHistory.Capacity, current.Points.Count);
        Assert.True(((ICollection<SystemStatusHistoryPoint>)current.Points).IsReadOnly);
    }

    [Fact]
    public void RenderingAndResizingSnapshotsNeverCreateExtraSamples()
    {
        var history = new SystemStatusHistory(); history.Add(Sample, Start);
        for (var index = 0; index < 100; index++) Assert.Single(history.Snapshot(Start.AddSeconds(1)).Points);
        Assert.Empty(history.Snapshot(Start.AddSeconds(61)).Points);
    }

    [Fact]
    public void PauseAndResumeKeepHistoryWithAnExplicitUnknownGap()
    {
        var history = new SystemStatusHistory();
        history.Add(Sample, Start); history.Add(Sample with { CpuPercent = 50 }, Start.AddSeconds(1));
        history.Pause(Start.AddSeconds(2));
        history.Add(Sample with { CpuPercent = null, UploadBytesPerSecond = null, DownloadBytesPerSecond = null }, Start.AddSeconds(10));
        history.Add(Sample with { CpuPercent = 75 }, Start.AddSeconds(11));
        var view = history.Snapshot(Start.AddSeconds(11));
        Assert.Equal(5, view.Points.Count);
        Assert.Equal(25, view.Points[0].Snapshot.CpuPercent);
        Assert.Equal(SystemStatusSnapshot.Empty, view.Points[2].Snapshot);
        Assert.Null(view.Points[3].Snapshot.CpuPercent);
        Assert.Equal(8UL, view.Points[3].Snapshot.MemoryUsedBytes);
        Assert.Equal(75, view.Points[4].Snapshot.CpuPercent);
        Assert.DoesNotContain(view.Points, point => point.Timestamp > Start.AddSeconds(2) && point.Timestamp < Start.AddSeconds(10));
    }

    [Fact]
    public void ImmediatePauseResumeCannotEraseTheCurveBreak()
    {
        var history = new SystemStatusHistory(); history.Add(Sample, Start); history.Pause(Start);
        history.Add(Sample with { CpuPercent = 75 }, Start);
        var points = history.Snapshot(Start).Points;
        Assert.Equal(3, points.Count);
        Assert.Equal(SystemStatusSnapshot.Empty, points[1].Snapshot);
        Assert.Equal(75, points[^1].Snapshot.CpuPercent);
    }

    [Fact]
    public void DuplicateTimestampsReplaceAReadingWithoutInflatingHistory()
    {
        var history = new SystemStatusHistory(); history.Add(Sample, Start);
        history.Add(Sample with { CpuPercent = 75 }, Start);
        Assert.Equal(75, Assert.Single(history.Snapshot(Start).Points).Snapshot.CpuPercent);
    }

    [Fact]
    public void LongSampleGapsBreakTheLineWithoutInterpolatedZeros()
    {
        var history = new SystemStatusHistory(); history.Add(Sample, Start);
        history.Add(Sample with { CpuPercent = 75 }, Start.AddSeconds(4));
        var points = history.Snapshot(Start.AddSeconds(4)).Points;
        Assert.Equal(3, points.Count);
        Assert.Equal(SystemStatusSnapshot.Empty, points[1].Snapshot);
        Assert.Equal(Start.AddSeconds(4), points[1].Timestamp);
        Assert.Equal(75, points[^1].Snapshot.CpuPercent);
    }

    [Fact]
    public void ThreeSecondIntervalStillConnectsItsMeasuredEndpoints()
    {
        var history = new SystemStatusHistory(); history.Add(Sample, Start); history.Add(Sample, Start.AddSeconds(3));
        Assert.Equal(2, history.Snapshot(Start.AddSeconds(3)).Points.Count);
    }

    [Fact]
    public void UnknownMetricsRemainIndependentFromMeasuredZero()
    {
        var sample = new SystemStatusSnapshot(null, 0, 32, 0, null);
        var history = new SystemStatusHistory(); history.Add(sample, Start);
        Assert.Equal(sample, Assert.Single(history.Snapshot(Start).Points).Snapshot);
    }

    [Fact]
    public void InvalidNumbersCannotContaminateCurvesOrTheirNetworkScale()
    {
        var history = new SystemStatusHistory();
        history.Add(new(double.NaN, 101, 100, -1, double.PositiveInfinity), Start);
        var view = history.Snapshot(Start);
        Assert.Equal(SystemStatusSnapshot.Empty, Assert.Single(view.Points).Snapshot);
        Assert.Equal(1024, view.NetworkScaleBytesPerSecond);
    }

    [Fact]
    public void UploadAndDownloadUseOneReadableScaleWhichAgesOutWithTheWindow()
    {
        var history = new SystemStatusHistory();
        history.Add(Sample with { UploadBytesPerSecond = 1025, DownloadBytesPerSecond = 50_000 }, Start);
        Assert.Equal(65_536, history.Snapshot(Start).NetworkScaleBytesPerSecond);
        history.Add(Sample with { UploadBytesPerSecond = 0, DownloadBytesPerSecond = 0 }, Start.AddSeconds(60));
        var current = history.Snapshot(Start.AddSeconds(61));
        Assert.Equal(1024, current.NetworkScaleBytesPerSecond);
        Assert.DoesNotContain(current.Points, point => point.Timestamp == Start);
    }

    [Fact]
    public void MaximumAcceptedNetworkRateStillHasAFiniteUpperScale()
    {
        var history = new SystemStatusHistory(); history.Add(Sample with { UploadBytesPerSecond = 1e18 }, Start);
        var scale = history.Snapshot(Start).NetworkScaleBytesPerSecond;
        Assert.Equal(Math.Pow(2, 60), scale);
        Assert.True(double.IsFinite(scale) && scale >= 1e18);
    }

    [Fact]
    public void BackwardWallClockChangesDiscardFutureData()
    {
        var history = new SystemStatusHistory(); history.Add(Sample, Start.AddSeconds(10));
        history.Add(Sample with { CpuPercent = 75 }, Start);
        Assert.Equal(75, Assert.Single(history.Snapshot(Start).Points).Snapshot.CpuPercent);
        Assert.Empty(history.Snapshot(Start.AddSeconds(-1)).Points);
        history.Add(Sample, Start); history.Pause(Start.AddSeconds(-1));
        Assert.Equal(SystemStatusSnapshot.Empty, Assert.Single(history.Snapshot(Start.AddSeconds(-1)).Points).Snapshot);
    }
}

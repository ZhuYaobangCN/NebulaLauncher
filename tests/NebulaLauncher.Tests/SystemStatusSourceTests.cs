using System.ComponentModel;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;
using NebulaLauncher.Infrastructure.Windows.Widgets;

namespace NebulaLauncher.Tests;

public sealed class SystemStatusSourceTests
{
    [Fact]
    public void WindowsNativeCountersCanBeReadWithoutMutatingTheDesktop()
    {
        var reader = new WindowsSystemStatusCounterReader();
        if (reader.ReadCpu() is { } cpu) Assert.True(cpu.Idle <= cpu.Kernel);
        var memory = reader.ReadMemory();
        Assert.NotNull(memory);
        Assert.True(memory.Total > 0 && memory.Available <= memory.Total);
        // An offline machine or an adapter changing state may legitimately provide no network sample.
        if (reader.ReadNetwork() is { } network) Assert.All(network.Keys, id => Assert.False(string.IsNullOrWhiteSpace(id)));
        var source = new WindowsSystemStatusSource();
        var first = source.Sample();
        Assert.Null(first.CpuPercent);
        Assert.Null(first.UploadBytesPerSecond);
        Assert.True(first.MemoryUsedBytes <= first.MemoryTotalBytes);
        var second = source.Sample();
        if (second.CpuPercent is { } load) Assert.InRange(load, 0, 100);
        if (second.UploadBytesPerSecond is { } upload) Assert.True(double.IsFinite(upload) && upload >= 0);
        if (second.DownloadBytesPerSecond is { } download) Assert.True(double.IsFinite(download) && download >= 0);
    }

    [Fact]
    public void FirstSampleShowsPhysicalMemoryAndWaitsForCounterDeltas()
    {
        var reader = new Reader();
        var source = new WindowsSystemStatusSource(reader, new Clock());
        var sample = source.Sample();
        Assert.Null(sample.CpuPercent);
        Assert.Null(sample.UploadBytesPerSecond);
        Assert.Null(sample.DownloadBytesPerSecond);
        Assert.Equal(600UL, sample.MemoryUsedBytes);
        Assert.Equal(1000UL, sample.MemoryTotalBytes);
    }

    [Fact]
    public void CpuSubtractsIdleOnceAndRatesUseActualMonotonicElapsedTime()
    {
        var reader = new Reader();
        var clock = new Clock();
        var source = new WindowsSystemStatusSource(reader, clock);
        source.Sample();
        clock.Advance(2000);
        reader.Cpu = new(140, 260, 220); // total delta 180, idle delta 40 -> 77.777...%
        reader.Network = Networks(("a", 1124, 2548), ("b", 522, 2078));
        var result = source.Sample();
        Assert.Equal(100 * 140.0 / 180.0, result.CpuPercent!.Value, 10);
        Assert.Equal(768.0, result.UploadBytesPerSecond);
        Assert.Equal(2048.0, result.DownloadBytesPerSecond);
    }

    [Fact]
    public void ConnectedIdleInterfacesShowRealZeroInsteadOfUnknown()
    {
        var reader = new Reader(); var clock = new Clock();
        var source = new WindowsSystemStatusSource(reader, clock);
        source.Sample(); clock.Advance(1000);
        reader.Cpu = new(200, 300, 100);
        var result = source.Sample();
        Assert.Equal(0, result.CpuPercent);
        Assert.Equal(0, result.UploadBytesPerSecond);
        Assert.Equal(0, result.DownloadBytesPerSecond);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(30_001)]
    public void NonPositiveOrStaleIntervalsRestartWithoutSpikes(int milliseconds)
    {
        var reader = new Reader(); var clock = new Clock();
        var source = new WindowsSystemStatusSource(reader, clock);
        source.Sample(); clock.Advance(milliseconds);
        reader.Cpu = new(150, 300, 300);
        var result = source.Sample();
        Assert.Null(result.CpuPercent);
        Assert.Null(result.UploadBytesPerSecond);
        Assert.Equal(600UL, result.MemoryUsedBytes);
    }

    [Fact]
    public void ResetDiscardsPreviousIntervalsAndSecondFreshSampleRecovers()
    {
        var reader = new Reader(); var clock = new Clock();
        var source = new WindowsSystemStatusSource(reader, clock);
        source.Sample(); source.Reset(); clock.Advance(1000);
        Assert.Null(source.Sample().CpuPercent);
        clock.Advance(1000); reader.Cpu = new(150, 300, 100);
        Assert.Equal(50, source.Sample().CpuPercent);
    }

    [Theory]
    [InlineData(99, 300, 100)]
    [InlineData(100, 199, 100)]
    [InlineData(100, 200, 99)]
    [InlineData(300, 250, 200)]
    [InlineData(250, 250, 100)]
    [InlineData(100, 200, 100)]
    public void InvalidOrResetCpuCountersCannotProduceFalseLoad(ulong idle, ulong kernel, ulong user)
    {
        var reader = new Reader(); var clock = new Clock();
        var source = new WindowsSystemStatusSource(reader, clock);
        source.Sample(); clock.Advance(1000); reader.Cpu = new(idle, kernel, user);
        Assert.Null(source.Sample().CpuPercent);
    }

    [Theory]
    [InlineData("added")]
    [InlineData("removed")]
    [InlineData("replaced")]
    [InlineData("reset")]
    [InlineData("disconnected")]
    public void AdapterChangesAndCounterResetsRestartNetworkBaseline(string change)
    {
        var reader = new Reader(); var clock = new Clock();
        var source = new WindowsSystemStatusSource(reader, clock);
        source.Sample(); clock.Advance(1000);
        reader.Network = change switch
        {
            "added" => Networks(("a", 1000, 1000), ("b", 1000, 1000), ("c", 1000, 1000)),
            "removed" => Networks(("a", 1000, 1000)),
            "replaced" => Networks(("a", 1000, 1000), ("c", 1000, 1000)),
            "reset" => Networks(("a", 1, 1000), ("b", 1000, 1000)),
            _ => Networks()
        };
        var result = source.Sample();
        Assert.Null(result.UploadBytesPerSecond);
        Assert.Null(result.DownloadBytesPerSecond);
        Assert.Equal(600UL, result.MemoryUsedBytes);
    }

    [Fact]
    public void ReadFailuresStayIndependentAndRequireFreshCounterBaseline()
    {
        var reader = new Reader(); var clock = new Clock();
        var source = new WindowsSystemStatusSource(reader, clock);
        source.Sample(); clock.Advance(1000);
        reader.ThrowCpu = true; reader.ThrowNetwork = true;
        var failed = source.Sample();
        Assert.Null(failed.CpuPercent); Assert.Null(failed.UploadBytesPerSecond);
        Assert.Equal(600UL, failed.MemoryUsedBytes);
        reader.ThrowCpu = false; reader.ThrowNetwork = false; reader.ThrowMemory = true;
        clock.Advance(1000);
        var fresh = source.Sample();
        Assert.Null(fresh.CpuPercent); Assert.Null(fresh.UploadBytesPerSecond);
        Assert.Null(fresh.MemoryUsedBytes); Assert.Null(fresh.MemoryTotalBytes);
        reader.Cpu = new(150, 300, 100); clock.Advance(1000);
        var recovered = source.Sample();
        Assert.Equal(50, recovered.CpuPercent); Assert.Equal(0, recovered.UploadBytesPerSecond);
        Assert.Null(recovered.MemoryUsedBytes);
    }

    [Theory]
    [InlineData(0, 0)]
    [InlineData(100, 101)]
    public void InvalidMemoryDoesNotUnderflow(ulong total, ulong available)
    {
        var reader = new Reader { Memory = new(total, available) };
        var result = new WindowsSystemStatusSource(reader, new Clock()).Sample();
        Assert.Null(result.MemoryUsedBytes); Assert.Null(result.MemoryTotalBytes);
    }

    [Fact]
    public void NetworkNativeLayoutMatchesWindowsX64Abi()
    {
        Assert.Equal(1352, Marshal.SizeOf<WindowsSystemStatusCounterReader.NetworkRow>());
        Assert.Equal(1152, Marshal.OffsetOf<WindowsSystemStatusCounterReader.NetworkRow>("Flags").ToInt32());
        Assert.Equal(1208, Marshal.OffsetOf<WindowsSystemStatusCounterReader.NetworkRow>("InOctets").ToInt32());
        Assert.Equal(1280, Marshal.OffsetOf<WindowsSystemStatusCounterReader.NetworkRow>("OutOctets").ToInt32());
    }

    [Theory]
    [InlineData(1, 1, 6, true)]
    [InlineData(5, 1, 71, true)]
    [InlineData(0, 1, 6, false)]
    [InlineData(3, 1, 6, false)]
    [InlineData(17, 1, 6, false)]
    [InlineData(33, 1, 6, false)]
    [InlineData(65, 1, 6, false)]
    [InlineData(129, 1, 6, false)]
    [InlineData(1, 2, 6, false)]
    [InlineData(1, 1, 24, false)]
    [InlineData(1, 1, 131, false)]
    public void NetworkUsesNativeHardwareFlagsInsteadOfNames(byte flags, uint status, uint type, bool include) =>
        Assert.Equal(include, WindowsSystemStatusCounterReader.IsConnectedHardware(flags, status, type));

    private static IReadOnlyDictionary<string, NetworkCounters> Networks(params (string Id, ulong Sent, ulong Received)[] items) =>
        items.ToDictionary(item => item.Id, item => new NetworkCounters(item.Sent, item.Received));

    private sealed class Reader : ISystemStatusCounterReader
    {
        public CpuCounters? Cpu = new(100, 200, 100);
        public MemoryCounters? Memory = new(1000, 400);
        public IReadOnlyDictionary<string, NetworkCounters>? Network = Networks(("a", 100, 500), ("b", 10, 30));
        public bool ThrowCpu, ThrowMemory, ThrowNetwork;
        public CpuCounters? ReadCpu() => ThrowCpu ? throw new Win32Exception() : Cpu;
        public MemoryCounters? ReadMemory() => ThrowMemory ? throw new Win32Exception() : Memory;
        public IReadOnlyDictionary<string, NetworkCounters>? ReadNetwork() => ThrowNetwork ? throw new NetworkInformationException() : Network;
    }

    private sealed class Clock : TimeProvider
    {
        private long _timestamp;
        public override long TimestampFrequency => 1000;
        public override long GetTimestamp() => _timestamp;
        public void Advance(long milliseconds) => _timestamp += milliseconds;
    }
}

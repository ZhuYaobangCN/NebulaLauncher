using System.ComponentModel;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;
using NebulaLauncher.Application.Widgets;

namespace NebulaLauncher.Infrastructure.Windows.Widgets;

/// <summary>Read-only counters; the caller owns scheduling and pauses sampling when the widget is hidden.</summary>
public sealed class WindowsSystemStatusSource : ISystemStatusSource
{
    private readonly object _gate = new();
    private readonly ISystemStatusCounterReader _reader;
    private readonly TimeProvider _time;
    private CpuCounters? _lastCpu;
    private IReadOnlyDictionary<string, NetworkCounters>? _lastNetwork;
    private long? _lastTimestamp;

    public WindowsSystemStatusSource() : this(new WindowsSystemStatusCounterReader(), TimeProvider.System) { }

    internal WindowsSystemStatusSource(ISystemStatusCounterReader reader, TimeProvider time)
    { _reader = reader; _time = time; }

    public SystemStatusSnapshot Sample()
    {
        lock (_gate)
        {
            var timestamp = _time.GetTimestamp();
            var elapsed = _lastTimestamp is { } previous ? _time.GetElapsedTime(previous, timestamp).TotalSeconds : 0;
            _lastTimestamp = timestamp;
            // A long suspension starts a fresh interval rather than displaying an old averaged rate.
            var validInterval = double.IsFinite(elapsed) && elapsed is > 0 and <= 30;
            var cpu = ReadSafely(_reader.ReadCpu);
            var memory = ReadSafely(_reader.ReadMemory);
            var network = ReadSafely(_reader.ReadNetwork);
            var cpuPercent = validInterval ? CpuUsage(_lastCpu, cpu) : null;
            var rates = validInterval ? NetworkRates(_lastNetwork, network, elapsed) : (null, null);
            _lastCpu = cpu;
            _lastNetwork = network;
            var validMemory = memory is { Total: > 0 } && memory.Available <= memory.Total;
            return new(cpuPercent, validMemory ? memory!.Total - memory.Available : null,
                validMemory ? memory!.Total : null, rates.Item1, rates.Item2);
        }
    }

    public void Reset()
    {
        lock (_gate) { _lastCpu = null; _lastNetwork = null; _lastTimestamp = null; }
    }

    private static T? ReadSafely<T>(Func<T?> read) where T : class
    {
        try { return read(); }
        catch (Exception exception) when (exception is Win32Exception or InvalidOperationException or
            NotSupportedException or UnauthorizedAccessException or System.Security.SecurityException or OverflowException)
        { return null; }
    }

    private static double? CpuUsage(CpuCounters? previous, CpuCounters? current)
    {
        if (previous is null || current is null || current.Idle > current.Kernel || previous.Idle > previous.Kernel ||
            current.Idle < previous.Idle || current.Kernel < previous.Kernel || current.User < previous.User) return null;
        // GetSystemTimes kernel time already includes idle time; subtract it once from the full delta.
        var total = (double)(current.Kernel - previous.Kernel) + (current.User - previous.User);
        var idle = (double)(current.Idle - previous.Idle);
        if (total <= 0 || idle > total) return null;
        return Math.Clamp((total - idle) / total * 100, 0, 100);
    }

    private static (double?, double?) NetworkRates(IReadOnlyDictionary<string, NetworkCounters>? previous,
        IReadOnlyDictionary<string, NetworkCounters>? current, double seconds)
    {
        if (previous is null || current is null || current.Count == 0 || previous.Count != current.Count) return (null, null);
        double sent = 0, received = 0;
        foreach (var (id, counters) in current)
        {
            if (!previous.TryGetValue(id, out var old) ||
                counters.Sent < old.Sent || counters.Received < old.Received) return (null, null);
            sent += counters.Sent - old.Sent;
            received += counters.Received - old.Received;
        }
        return (sent / seconds, received / seconds);
    }
}

internal sealed record CpuCounters(ulong Idle, ulong Kernel, ulong User);
internal sealed record MemoryCounters(ulong Total, ulong Available);
internal sealed record NetworkCounters(ulong Sent, ulong Received);

internal interface ISystemStatusCounterReader
{
    CpuCounters? ReadCpu();
    MemoryCounters? ReadMemory();
    IReadOnlyDictionary<string, NetworkCounters>? ReadNetwork();
}

internal sealed class WindowsSystemStatusCounterReader : ISystemStatusCounterReader
{
    public CpuCounters? ReadCpu()
    {
        // GetSystemTimes covers only the calling processor group on >64 processor systems.
        if (GetActiveProcessorCount(0xFFFF) > 64 || !GetSystemTimes(out var idle, out var kernel, out var user)) return null;
        return new(idle.Value, kernel.Value, user.Value);
    }

    public MemoryCounters? ReadMemory()
    {
        var memory = new MemoryStatus { Length = (uint)Marshal.SizeOf<MemoryStatus>() };
        return GlobalMemoryStatusEx(ref memory) ? new(memory.TotalPhysical, memory.AvailablePhysical) : null;
    }

    public IReadOnlyDictionary<string, NetworkCounters>? ReadNetwork()
    {
        var result = new Dictionary<string, NetworkCounters>(StringComparer.Ordinal);
        foreach (var adapter in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (adapter.OperationalStatus != OperationalStatus.Up ||
                adapter.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel) continue;
            if (!Guid.TryParse(adapter.Id, out var interfaceGuid) ||
                ConvertInterfaceGuidToLuid(ref interfaceGuid, out var luid) != 0) return null;
            var row = new NetworkRow { InterfaceLuid = luid };
            if (GetIfEntry2(ref row) != 0) return null;
            // HardwareInterface is supplied by the network stack, not guessed from adapter names.
            // Exclude virtual switches/VPN/TUN so their bytes do not duplicate the physical interface.
            if (!IsConnectedHardware(row.Flags, row.OperStatus, row.Type)) continue;
            if (!result.TryAdd(adapter.Id, new(row.OutOctets, row.InOctets))) return null;
        }
        return result;
    }

    internal static bool IsConnectedHardware(byte flags, uint operationalStatus, uint type) =>
        (flags & 1) != 0 && (flags & (2 | 16 | 32 | 64 | 128)) == 0 && operationalStatus == 1 && type is not (24 or 131);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    internal struct NetworkRow
    {
        public ulong InterfaceLuid;
        public uint InterfaceIndex;
        public Guid InterfaceGuid;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 257)] public string Alias;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 257)] public string Description;
        public uint PhysicalAddressLength;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 32)] public byte[] PhysicalAddress;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 32)] public byte[] PermanentPhysicalAddress;
        public uint Mtu, Type, TunnelType, MediaType, PhysicalMediumType, AccessType, DirectionType;
        public byte Flags;
        public uint OperStatus, AdminStatus, MediaConnectState;
        public Guid NetworkGuid;
        public uint ConnectionType;
        public ulong TransmitLinkSpeed, ReceiveLinkSpeed, InOctets, InUcastPkts, InNUcastPkts, InDiscards,
            InErrors, InUnknownProtos, InUcastOctets, InMulticastOctets, InBroadcastOctets,
            OutOctets, OutUcastPkts, OutNUcastPkts, OutDiscards, OutErrors, OutUcastOctets,
            OutMulticastOctets, OutBroadcastOctets, OutQLen;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct FileTime
    {
        public uint Low, High;
        public readonly ulong Value => ((ulong)High << 32) | Low;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MemoryStatus
    {
        public uint Length, MemoryLoad;
        public ulong TotalPhysical, AvailablePhysical, TotalPageFile, AvailablePageFile,
            TotalVirtual, AvailableVirtual, AvailableExtendedVirtual;
    }

    [DllImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetSystemTimes(out FileTime idle, out FileTime kernel, out FileTime user);

    [DllImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GlobalMemoryStatusEx(ref MemoryStatus memory);

    [DllImport("kernel32.dll")]
    private static extern uint GetActiveProcessorCount(ushort groupNumber);

    [DllImport("iphlpapi.dll")]
    private static extern uint ConvertInterfaceGuidToLuid(ref Guid interfaceGuid, out ulong luid);

    [DllImport("iphlpapi.dll", CharSet = CharSet.Unicode)]
    private static extern uint GetIfEntry2(ref NetworkRow row);
}

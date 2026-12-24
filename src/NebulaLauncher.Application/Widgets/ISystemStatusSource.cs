namespace NebulaLauncher.Application.Widgets;

/// <summary>Transient local measurements. Null means unavailable or awaiting a second counter sample.</summary>
public sealed record SystemStatusSnapshot(double? CpuPercent, ulong? MemoryUsedBytes, ulong? MemoryTotalBytes,
    double? UploadBytesPerSecond, double? DownloadBytesPerSecond)
{
    public static SystemStatusSnapshot Empty { get; } = new(null, null, null, null, null);
}

public interface ISystemStatusSource
{
    SystemStatusSnapshot Sample();
    void Reset();
}

public sealed record SystemStatusDisplay(string Cpu, string Memory, string MemoryDetail, string Upload,
    string Download, double CpuProgress, double MemoryProgress);

public interface ISystemStatusScriptEngine
{
    SystemStatusDisplay RenderSystemStatus(SystemStatusSnapshot snapshot);
    string RenderNetworkScale(double bytesPerSecond) => "—";
}

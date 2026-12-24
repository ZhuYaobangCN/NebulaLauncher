using System.Diagnostics;
using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;

namespace NebulaLauncher.Infrastructure.Windows.Maintenance;

public static class MaintenanceTemporaryCleanup
{
    public static string GeneratePowerShellScript(string temporary, string nonce, int workerId)
    {
        if (!Regex.IsMatch(nonce, "\\A[0-9a-f]{32}\\z", RegexOptions.CultureInvariant) || workerId <= 0)
            throw new ArgumentException("临时维护清理请求无效。");
        var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(temporary));
        var expected = Path.Combine(Path.GetTempPath(), "NebulaLauncher-Uninstall-" + nonce);
        if (!Path.IsPathFullyQualified(temporary) || !root.Equals(Path.TrimEndingDirectorySeparator(Path.GetFullPath(expected)), StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("临时维护目录不属于本次卸载。");
        using var worker = Process.GetProcessById(workerId);
        var started = worker.StartTime.ToUniversalTime().Ticks;
        var assembly = typeof(MaintenanceTemporaryCleanup).Assembly;
        var name = assembly.GetManifestResourceNames().Single(resource => resource.EndsWith("MaintenanceTemporaryCleanupNative.cs", StringComparison.Ordinal));
        using var stream = assembly.GetManifestResourceStream(name) ?? throw new InvalidOperationException("维护清理源码未打包。");
        using var reader = new StreamReader(stream, Encoding.UTF8);
        using var compressed = new MemoryStream();
        using (var gzip = new GZipStream(compressed, CompressionLevel.SmallestSize, leaveOpen: true))
            gzip.Write(Encoding.UTF8.GetBytes(reader.ReadToEnd()));
        var source = Convert.ToBase64String(compressed.ToArray());
        var escapedRoot = root.Replace("'", "''", StringComparison.Ordinal);
        var script = "$ErrorActionPreference='Stop'; " +
            "$taskWorker=Get-Process -Id " + workerId + " -ErrorAction SilentlyContinue; " +
            "if($taskWorker -and $taskWorker.StartTime.ToUniversalTime().Ticks -eq " + started + "){$taskWorker.WaitForExit()}; " +
            "$taskBytes=[Convert]::FromBase64String('" + source + "'); " +
            "$taskBuffer=New-Object IO.MemoryStream(,$taskBytes); " +
            "$taskGzip=New-Object IO.Compression.GZipStream($taskBuffer,[IO.Compression.CompressionMode]::Decompress); " +
            "$taskReader=New-Object IO.StreamReader($taskGzip,[Text.Encoding]::UTF8); " +
            "try{$taskSource=$taskReader.ReadToEnd()}finally{$taskReader.Dispose();$taskGzip.Dispose();$taskBuffer.Dispose()}; " +
            "Add-Type -TypeDefinition $taskSource -Language CSharp; $taskReason=''; " +
            "$taskSuccess=[NebulaLauncher.Infrastructure.Windows.Maintenance.MaintenanceTemporaryCleanupNative]::TryClean('" + escapedRoot + "','" + nonce + "',[IO.Path]::GetTempPath(),[ref]$taskReason); " +
            "if(!$taskSuccess){exit 1}";
        if (Convert.ToBase64String(Encoding.Unicode.GetBytes(script)).Length > 30000)
            throw new InvalidOperationException("维护清理脚本超过安全的进程参数长度，保留临时目录。");
        return script;
    }
}

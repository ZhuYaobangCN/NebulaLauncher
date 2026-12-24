using System.Diagnostics;
using System.Runtime.InteropServices;

namespace NebulaLauncher.Infrastructure.Windows.Network;

public static class ClashVergeClientOpener
{
    public static void Open(string configuredPath)
    {
        foreach (var process in Process.GetProcessesByName("clash-verge"))
        {
            using (process)
            {
                var handle = process.MainWindowHandle;
                if (handle != 0) { ShowWindow(handle, 9); SetForegroundWindow(handle); return; }
            }
        }
        var path = configuredPath;
        if (path.Length == 0)
        {
            var candidates = new[]
            {
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Clash Verge", "clash-verge.exe"),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Clash Verge", "clash-verge.exe")
            };
            path = candidates.FirstOrDefault(File.Exists) ?? "";
        }
        if (!File.Exists(path) || !Path.GetExtension(path).Equals(".exe", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("未找到 Clash Verge Rev，请在“网络与代理”选择客户端程序。" );
        Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
    }
    [DllImport("user32.dll")] private static extern bool ShowWindow(nint handle, int command);
    [DllImport("user32.dll")] private static extern bool SetForegroundWindow(nint handle);
}

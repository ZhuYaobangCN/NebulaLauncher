using System.Runtime.InteropServices;

namespace NebulaLauncher.Infrastructure.Windows.Network;

public sealed class WindowsSystemProxyReader
{
    public bool? ReadEnabled()
    {
        ProxyConfig config = default;
        try
        {
            if (!WinHttpGetIEProxyConfigForCurrentUser(out config)) return null;
            return config.AutoDetect || config.AutoConfigUrl != 0 || config.Proxy != 0;
        }
        finally
        {
            if (config.AutoConfigUrl != 0) GlobalFree(config.AutoConfigUrl);
            if (config.Proxy != 0) GlobalFree(config.Proxy);
            if (config.ProxyBypass != 0) GlobalFree(config.ProxyBypass);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ProxyConfig
    {
        [MarshalAs(UnmanagedType.Bool)] public bool AutoDetect;
        public nint AutoConfigUrl;
        public nint Proxy;
        public nint ProxyBypass;
    }
    [DllImport("winhttp.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool WinHttpGetIEProxyConfigForCurrentUser(out ProxyConfig config);
    [DllImport("kernel32.dll")] private static extern nint GlobalFree(nint memory);
}

using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;
using Microsoft.Win32.SafeHandles;
using NebulaLauncher.Infrastructure.Windows.Interop;

namespace NebulaLauncher.Infrastructure.Windows.Maintenance;

public sealed class WindowsInstallationProcesses : IInstallationProcesses
{
    public string CurrentUserSid { get; }
    public int CurrentSessionId { get; }

    public WindowsInstallationProcesses()
    {
        using var identity = WindowsIdentity.GetCurrent();
        using var process = Process.GetCurrentProcess();
        CurrentUserSid = identity.User?.Value ?? throw new InvalidOperationException("The current Windows user has no SID.");
        CurrentSessionId = process.SessionId;
    }

    public InstallationProcessSnapshot Snapshot(string executablePath)
    {
        var matches = new List<InstallationProcess>(); var warnings = new List<string>();
        Process[] candidates;
        try { candidates = Process.GetProcessesByName(Path.GetFileNameWithoutExtension(executablePath)); }
        catch (Exception exception) { return new([], false, ["无法读取进程清单：" + exception.Message]); }
        foreach (var process in candidates)
        {
            using (process)
            {
                try
                {
                    var info = Read(process.Id, executablePath);
                    if (info is not null && string.Equals(info.ExecutablePath, executablePath, StringComparison.OrdinalIgnoreCase)) matches.Add(info);
                }
                catch (Exception exception) when (exception is Win32Exception or InvalidOperationException or UnauthorizedAccessException or ArgumentException)
                {
                    // An unidentifiable same-name process may hold this installation.
                    // Other-user access failures are not converted to "no instance".
                    warnings.Add("无法确认同名启动器进程的归属，已停止维护：" + exception.Message);
                }
            }
        }
        return new(matches, warnings.Count == 0, warnings);
    }

    public async Task<bool> RequestShutdownAsync(InstallationProcess process, TimeSpan timeout, CancellationToken cancellationToken)
    {
        var current = Read(process.ProcessId, process.ExecutablePath);
        if (current is null || current.CreationTime != process.CreationTime) return false;
        if (current.OwnerSid != CurrentUserSid || current.SessionId != CurrentSessionId ||
            !string.Equals(current.ExecutablePath, process.ExecutablePath, StringComparison.OrdinalIgnoreCase)) return false;
        return await WindowsInstanceShutdown.RequestShutdownAsync(process.ProcessId, process.ExecutablePath, cancellationToken, timeout);
    }

    public async Task WaitForExitAsync(InstallationProcess process, CancellationToken cancellationToken)
    {
        Process target;
        try { target = Process.GetProcessById(process.ProcessId); }
        catch (ArgumentException) { return; }
        using (target)
        {
            var current = Read(process.ProcessId, process.ExecutablePath);
            if (current is null || current.CreationTime != process.CreationTime) return;
            await target.WaitForExitAsync(cancellationToken);
        }
    }

    private static InstallationProcess? Read(int processId, string expectedPath)
    {
        using var handle = OpenProcess(0x1000, false, processId); // PROCESS_QUERY_LIMITED_INFORMATION
        if (handle.IsInvalid)
        {
            var error = Marshal.GetLastWin32Error();
            if (error == 87) return null; // PID has exited.
            throw new Win32Exception(error);
        }
        var path = new StringBuilder(32768); var length = path.Capacity;
        if (!QueryFullProcessImageName(handle, 0, path, ref length)) throw new Win32Exception(Marshal.GetLastWin32Error());
        var actualPath = Path.GetFullPath(path.ToString());
        if (!string.Equals(actualPath, expectedPath, StringComparison.OrdinalIgnoreCase)) return null;
        if (!GetProcessTimes(handle, out var created, out _, out _, out _)) throw new Win32Exception(Marshal.GetLastWin32Error());
        if (!ProcessIdToSessionId((uint)processId, out var session)) throw new Win32Exception(Marshal.GetLastWin32Error());
        if (!OpenProcessToken(handle, 0x0008, out var token)) throw new Win32Exception(Marshal.GetLastWin32Error());
        using (token)
        {
            GetTokenInformation(token, 1, 0, 0, out var needed); // TokenUser
            if (needed <= 0 || needed > 65536) throw new Win32Exception(Marshal.GetLastWin32Error());
            var buffer = Marshal.AllocHGlobal(needed);
            try
            {
                if (!GetTokenInformation(token, 1, buffer, needed, out _)) throw new Win32Exception(Marshal.GetLastWin32Error());
                var sid = new SecurityIdentifier(Marshal.ReadIntPtr(buffer)).Value;
                return new(processId, created, actualPath, sid, checked((int)session));
            }
            finally { Marshal.FreeHGlobal(buffer); }
        }
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern SafeProcessHandle OpenProcess(uint access, [MarshalAs(UnmanagedType.Bool)] bool inherit, int processId);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool QueryFullProcessImageName(SafeProcessHandle process, uint flags, StringBuilder path, ref int length);
    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetProcessTimes(SafeProcessHandle process, out long created, out long exited, out long kernel, out long user);
    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ProcessIdToSessionId(uint processId, out uint sessionId);
    [DllImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool OpenProcessToken(SafeProcessHandle process, uint access, out SafeAccessTokenHandle token);
    [DllImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetTokenInformation(SafeAccessTokenHandle token, int informationClass, nint information, int length, out int needed);
}

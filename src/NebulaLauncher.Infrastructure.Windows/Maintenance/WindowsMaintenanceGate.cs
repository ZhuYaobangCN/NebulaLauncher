using System.Security.Cryptography;
using System.Text;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Security.Principal;
using Microsoft.Win32.SafeHandles;

namespace NebulaLauncher.Infrastructure.Windows.Maintenance;

/// <summary>
/// Serializes launch entry and installation maintenance for one executable path,
/// including across user sessions. The owning worker keeps Mutex thread affinity
/// while callers perform asynchronous maintenance.
/// </summary>
public sealed class WindowsMaintenanceGate : IDisposable
{
    private const uint Synchronize = 0x00100000;
    private const uint ModifyState = 0x0001;
    private const uint WaitTimeout = 258;
    private readonly ManualResetEventSlim _release = new();
    private readonly ManualResetEventSlim _started = new();
    private readonly Thread _owner;
    private bool _acquired;
    private string? _error;
    private int _disposed;

    private WindowsMaintenanceGate(string name)
    {
        _owner = new Thread(() => OwnMutex(name)) { IsBackground = true, Name = "Nebula installation gate" };
        _owner.Start();
        _started.Wait();
    }

    public static string GetMutexName(string executablePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(executablePath);
        if (!Path.IsPathFullyQualified(executablePath)) throw new ArgumentException("An absolute executable path is required.", nameof(executablePath));
        var normalized = Path.GetFullPath(executablePath).ToUpperInvariant();
        if (!string.Equals(Path.GetFileName(normalized), "NebulaLauncher.App.exe", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("The maintenance gate must identify the launcher executable.", nameof(executablePath));
        return "Global\\NebulaLauncher-Maintenance-" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(normalized)));
    }

    /// <summary>Returns false for busy or inaccessible gates; maintenance must then stop.</summary>
    public static bool TryAcquire(string executablePath, out WindowsMaintenanceGate? gate, out string? error)
    {
        var candidate = new WindowsMaintenanceGate(GetMutexName(executablePath));
        if (candidate._acquired) { gate = candidate; error = null; return true; }
        error = candidate._error ?? "该安装正在启动或维护，请稍后重试。";
        candidate.Dispose(); gate = null; return false;
    }

    /// <summary>Launch entry holds the same short gate until its shutdown listener is registered.</summary>
    public static bool TryEnterRuntime(string executablePath, out WindowsMaintenanceGate? gate, out string? error) =>
        TryAcquire(executablePath, out gate, out error);

    /// <summary>
    /// Held-state observation for an elevated installer: Everyone may synchronize,
    /// while only the creating user or SYSTEM can release the mutex. The DACL
    /// and the legitimate owner's held state are never changed by this probe.
    /// </summary>
    public static bool TryVerifyHeld(string executablePath, out string? error)
    {
        var name = GetMutexName(executablePath);
        var held = false; string? failure = null;
        // A mutex wait can acquire an unheld object even with SYNCHRONIZE-only
        // access. Its short owner thread must exit before returning, so a failed
        // probe cannot leave ownership attached to the installer's long-lived UI.
        var probe = new Thread(() =>
        {
            using var handle = OpenMutex(Synchronize, false, name);
            if (handle.IsInvalid)
            { failure = "无法确认原用户的维护保护，已停止安装：" + new Win32Exception(Marshal.GetLastWin32Error()).Message; return; }
            held = WaitForSingleObject(handle, 0) == WaitTimeout;
            if (!held) failure = "安装维护保护未持有，已停止安装。";
        }) { IsBackground = true, Name = "Nebula installation gate probe" };
        probe.Start(); probe.Join();
        error = failure; return held;
    }

    private void OwnMutex(string name)
    {
        SafeWaitHandle? mutex = null;
        nint descriptor = 0;
        try
        {
            using var user = WindowsIdentity.GetCurrent();
            var sid = user.User?.Value ?? throw new InvalidOperationException("The current Windows user has no SID.");
            // Cross-account UAC installers can only test whether the gate is held.
            // The creating user and SYSTEM retain full ownership; Everyone receives
            // no MODIFY_STATE, WRITE_DAC or WRITE_OWNER rights.
            var security = $"D:P(A;;GA;;;SY)(A;;GA;;;{sid})(A;;0x00100000;;;WD)";
            if (!ConvertStringSecurityDescriptorToSecurityDescriptor(security, 1, out descriptor, out _))
                throw new Win32Exception(Marshal.GetLastWin32Error());
            var attributes = new SecurityAttributes { Length = Marshal.SizeOf<SecurityAttributes>(), SecurityDescriptor = descriptor };
            mutex = CreateMutexEx(ref attributes, name, 0, Synchronize | ModifyState);
            if (mutex.IsInvalid) throw new Win32Exception(Marshal.GetLastWin32Error());
            var wait = WaitForSingleObject(mutex, 0);
            if (wait == 0 || wait == 0x80) _acquired = true;
            else if (wait != WaitTimeout) throw new Win32Exception(Marshal.GetLastWin32Error());
        }
        catch (Exception exception) when (exception is UnauthorizedAccessException or IOException or Win32Exception or InvalidOperationException)
        { _error = "无法确认安装维护状态，已停止本次操作：" + exception.Message; }
        finally { if (descriptor != 0) LocalFree(descriptor); _started.Set(); }
        try { if (_acquired) _release.Wait(); }
        finally
        {
            if (_acquired) ReleaseMutex(mutex!);
            mutex?.Dispose();
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        _release.Set();
        _owner.Join();
        _release.Dispose(); _started.Dispose();
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SecurityAttributes
    {
        public int Length;
        public nint SecurityDescriptor;
        [MarshalAs(UnmanagedType.Bool)] public bool InheritHandle;
    }

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ConvertStringSecurityDescriptorToSecurityDescriptor(string descriptor, uint revision, out nint security, out uint size);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeWaitHandle CreateMutexEx(ref SecurityAttributes attributes, string name, uint flags, uint access);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeWaitHandle OpenMutex(uint access, [MarshalAs(UnmanagedType.Bool)] bool inherit, string name);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern uint WaitForSingleObject(SafeWaitHandle handle, uint milliseconds);
    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ReleaseMutex(SafeWaitHandle handle);
    [DllImport("kernel32.dll")]
    private static extern nint LocalFree(nint pointer);
}

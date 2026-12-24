using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;

namespace NebulaLauncher.Infrastructure.Windows.Maintenance;

public sealed record InstallationUserContext(string OwnerSid, bool IsElevated)
{
    public static InstallationUserContext Capture()
    {
        using var identity = WindowsIdentity.GetCurrent();
        return new(identity.User?.Value ?? "", new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator));
    }
}

public sealed record InstallationOwnershipReceipt(int Format, string OwnerSid, string DataRoot, IReadOnlyList<string> Owners)
{
    [JsonExtensionData] public Dictionary<string, JsonElement>? AdditionalData { get; init; }
}

public sealed record OwnershipRegistrationResult(bool Success, IReadOnlyList<string> Warnings);
public sealed record OwnedDataRoot(string DataRoot, InstallationOwnershipReceipt Receipt, string ReceiptDigest);
public sealed record OwnershipRootsResult(IReadOnlyList<OwnedDataRoot> Roots, IReadOnlyList<string> Warnings);

/// <summary>Only the ordinary current user's HKCU registry is used. Tests supply an in-memory implementation.</summary>
public interface IInstallationUsageRegistry
{
    IReadOnlyList<string> Read(string installationId);
    void Write(string installationId, IReadOnlyList<string> dataRoots);
    void Remove(string installationId);
}

public sealed class WindowsInstallationUsageRegistry : IInstallationUsageRegistry
{
    private const string KeyRoot = @"Software\NebulaLauncher\Installations";
    public IReadOnlyList<string> Read(string installationId)
    {
        using var key = Registry.CurrentUser.OpenSubKey(KeyRoot + "\\" + installationId);
        var value = key?.GetValue("DataRoots", null, RegistryValueOptions.DoNotExpandEnvironmentNames);
        return value switch { null => [], string[] roots => roots, _ => throw new InvalidDataException("安装数据登记格式异常，保留已有登记。") };
    }
    public void Write(string installationId, IReadOnlyList<string> dataRoots)
    {
        using var key = Registry.CurrentUser.CreateSubKey(KeyRoot + "\\" + installationId);
        key.SetValue("DataRoots", dataRoots.ToArray(), RegistryValueKind.MultiString);
    }
    public void Remove(string installationId)
    {
        // Unknown registry values are retained, even when this installation's roots have been removed.
        using var key = Registry.CurrentUser.OpenSubKey(KeyRoot + "\\" + installationId, writable: true);
        key?.DeleteValue("DataRoots", throwOnMissingValue: false);
    }
}

public sealed class InstallationOwnershipStore
{
    public const string ReceiptFileName = ".nebula-ownership.json";
    public const int MaximumRoots = 128;
    public const int MaximumOwners = 64;
    private const int MaximumReceiptBytes = 65536;
    private static readonly JsonSerializerOptions JsonOptions = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase, WriteIndented = true };
    private readonly IInstallationUsageRegistry _registry;
    public InstallationUserContext User { get; }

    public InstallationOwnershipStore(IInstallationUsageRegistry? registry = null, InstallationUserContext? user = null)
    { _registry = registry ?? new WindowsInstallationUsageRegistry(); User = user ?? InstallationUserContext.Capture(); }

    public static OwnershipRegistrationResult RecordCurrentUserUsage(string executablePath, string dataRoot) =>
        new InstallationOwnershipStore().RegisterUsage(executablePath, dataRoot);

    public OwnershipRegistrationResult RegisterUsage(string executablePath, string dataRoot)
    {
        try
        {
            RequireOrdinaryUser();
            var executable = NormalizeExecutable(executablePath); var root = NormalizeDataRoot(dataRoot);
            using var mutex = AcquireRootMutex(root);
            using var paths = OwnedDataPathLease.Open(root);
            var existing = ReadReceipt(root);
            var receipt = existing?.Receipt ?? new(1, User.OwnerSid, root, []);
            if (existing is not null) ValidateReceipt(receipt, root);
            if (!receipt.Owners.Contains(executable, StringComparer.OrdinalIgnoreCase))
            {
                if (receipt.Owners.Count >= MaximumOwners) throw new InvalidDataException("数据目录关联的安装数量过多，保留原记录。");
                receipt = receipt with { Owners = [.. receipt.Owners, executable] };
            }
            var installationId = CreateInstallationId(executable);
            var roots = _registry.Read(installationId).Select(NormalizeDataRoot).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            if (!roots.Contains(root, StringComparer.OrdinalIgnoreCase)) roots.Add(root);
            if (roots.Count > MaximumRoots) throw new InvalidDataException("安装的数据目录登记数量超过 128，保留原记录。");
            WriteReceipt(root, receipt, existing?.ReceiptDigest);
            _registry.Write(installationId, roots);
            return new(true, []);
        }
        catch (Exception exception) when (IsStorageFailure(exception)) { return new(false, ["未能登记本安装的数据归属，卸载时将保留无法确认的数据：" + exception.Message]); }
    }

    public OwnershipRootsResult GetOwnedDataRoots(string executablePath)
    {
        var roots = new List<OwnedDataRoot>(); var warnings = new List<string>();
        try
        {
            RequireOrdinaryUser();
            var executable = NormalizeExecutable(executablePath);
            var registered = _registry.Read(CreateInstallationId(executable));
            if (registered.Count > MaximumRoots) throw new InvalidDataException("安装数据登记数量异常，已停止读取。");
            foreach (var candidate in registered.Distinct(StringComparer.OrdinalIgnoreCase))
            {
                try
                {
                    var root = NormalizeDataRoot(candidate);
                    using var paths = OwnedDataPathLease.Open(root);
                    var owned = ReadReceipt(root) ?? throw new InvalidDataException("没有数据归属收据，保留旧目录。");
                    ValidateReceipt(owned.Receipt, root);
                    if (!owned.Receipt.Owners.Contains(executable, StringComparer.OrdinalIgnoreCase))
                        throw new InvalidDataException("数据收据不属于本安装，保留该目录。");
                    roots.Add(owned);
                }
                catch (Exception exception) when (IsStorageFailure(exception)) { warnings.Add("保留数据目录：" + exception.Message); }
            }
            if (registered.Count == 0) warnings.Add("没有可确认的当前用户数据登记；未登记的旧版本或自选目录已保留。");
        }
        catch (Exception exception) when (IsStorageFailure(exception)) { warnings.Add("保留所有用户数据：" + exception.Message); }
        return new(roots, warnings);
    }

    public static string CreateInstallationId(string executablePath) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(NormalizeExecutable(executablePath).ToUpperInvariant())));

    internal void RequireOrdinaryUser()
    {
        if (User.IsElevated || string.IsNullOrWhiteSpace(User.OwnerSid) || User.OwnerSid is "S-1-5-18" or "S-1-5-19" or "S-1-5-20")
            throw new InvalidOperationException("无法确认原交互用户的普通权限身份，保留用户数据及入口。");
    }

    internal static string NormalizeExecutable(string executable)
    {
        if (!Path.IsPathFullyQualified(executable) || executable.Any(c => char.IsControl(c) || c == '"') ||
            !Path.GetFileName(executable).Equals("NebulaLauncher.App.exe", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("安装程序路径必须是完整的 NebulaLauncher.App.exe 路径。");
        return Path.GetFullPath(executable);
    }

    internal static string NormalizeDataRoot(string root)
    {
        if (!Path.IsPathFullyQualified(root) || root.StartsWith(@"\\", StringComparison.Ordinal) || root.Any(c => char.IsControl(c) || c == '"'))
            throw new InvalidDataException("数据目录必须是本地完整路径，网络及设备路径保留。");
        var full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
        if (string.Equals(full, Path.TrimEndingDirectorySeparator(Path.GetPathRoot(full)!), StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("磁盘根目录不能作为可清理的数据目录。");
        return full;
    }

    internal void ValidateReceipt(InstallationOwnershipReceipt receipt, string root)
    {
        if (receipt.Format != 1 || receipt.OwnerSid != User.OwnerSid ||
            !string.Equals(NormalizeDataRoot(receipt.DataRoot), root, StringComparison.OrdinalIgnoreCase) ||
            receipt.Owners is null || receipt.Owners.Count is 0 or > MaximumOwners ||
            receipt.Owners.Distinct(StringComparer.OrdinalIgnoreCase).Count() != receipt.Owners.Count)
            throw new InvalidDataException("数据归属收据版本、用户或目录不一致，保留目录。");
        foreach (var owner in receipt.Owners) _ = NormalizeExecutable(owner);
    }

    internal OwnedDataRoot? ReadReceipt(string root)
    {
        var path = Path.Combine(root, ReceiptFileName);
        if (!File.Exists(path)) return null;
        using var stream = OwnedDataPathLease.OpenReadFile(path);
        if (stream.Length > MaximumReceiptBytes) throw new InvalidDataException("数据归属收据过大，保留目录。");
        var bytes = new byte[checked((int)stream.Length)]; stream.ReadExactly(bytes);
        var receipt = JsonSerializer.Deserialize<InstallationOwnershipReceipt>(bytes, JsonOptions) ?? throw new InvalidDataException("数据归属收据为空。");
        return new(root, receipt, Convert.ToHexString(SHA256.HashData(bytes)));
    }

    internal void WriteReceipt(string root, InstallationOwnershipReceipt receipt, string? expectedDigest)
    {
        var current = ReadReceipt(root);
        if (current?.ReceiptDigest != expectedDigest) throw new InvalidOperationException("数据归属收据已改变，保留原记录。");
        var bytes = JsonSerializer.SerializeToUtf8Bytes(receipt, JsonOptions);
        if (bytes.Length > MaximumReceiptBytes) throw new InvalidDataException("数据归属收据过大，保留原记录。");
        var temporary = Path.Combine(root, ".nebula-ownership-" + Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            { stream.Write(bytes); stream.Flush(flushToDisk: true); }
            if (ReadReceipt(root)?.ReceiptDigest != expectedDigest) throw new InvalidOperationException("数据归属收据已改变，保留原记录。");
            File.Move(temporary, Path.Combine(root, ReceiptFileName), overwrite: expectedDigest is not null);
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }

    internal void RemoveRegistryUsage(string executable) => _registry.Remove(CreateInstallationId(executable));
    internal void UpdateRegistryUsage(string executable, IReadOnlyList<string> roots)
    { if (roots.Count == 0) RemoveRegistryUsage(executable); else _registry.Write(CreateInstallationId(executable), roots); }

    internal RootMutex AcquireRootMutex(string root) => new(root, User.OwnerSid);
    internal sealed class RootMutex : IDisposable
    {
        private readonly Mutex _mutex; private bool _owned;
        public RootMutex(string root, string sid)
        {
            var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(root.ToUpperInvariant() + "|" + sid)));
            _mutex = new Mutex(false, "Global\\NebulaLauncher-DataOwnership-" + hash);
            try { _owned = _mutex.WaitOne(TimeSpan.FromSeconds(3)); }
            catch (AbandonedMutexException) { _owned = true; }
            catch { _mutex.Dispose(); throw; }
            if (!_owned) { _mutex.Dispose(); throw new IOException("数据归属正在由其他实例处理，保留当前目录。"); }
        }
        public void Dispose() { if (_owned) { _owned = false; _mutex.ReleaseMutex(); } _mutex.Dispose(); }
    }

    internal static bool IsStorageFailure(Exception exception) => exception is IOException or UnauthorizedAccessException or
        InvalidDataException or InvalidOperationException or ArgumentException or JsonException or NotSupportedException or Win32Exception;
}

/// <summary>Holds every ancestor without FILE_SHARE_DELETE and opens reparse points themselves, never their destinations.</summary>
internal sealed class OwnedDataPathLease : IDisposable
{
    private readonly Dictionary<string, SafeFileHandle> _directories = new(StringComparer.OrdinalIgnoreCase);
    private OwnedDataPathLease() { }
    public static OwnedDataPathLease Open(string path)
    {
        var lease = new OwnedDataPathLease();
        try { lease.HoldDirectory(path); return lease; } catch { lease.Dispose(); throw; }
    }
    public void HoldDirectory(string path)
    {
        var full = Path.GetFullPath(path); var root = Path.GetPathRoot(full)!;
        if (root.StartsWith(@"\\", StringComparison.Ordinal)) throw new InvalidDataException("网络及设备路径不能清理。");
        var current = root; Hold(current);
        foreach (var part in full[root.Length..].Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries))
        { current = Path.Combine(current, part); Hold(current); }
    }
    private void Hold(string path)
    {
        if (_directories.ContainsKey(path)) return;
        var handle = OpenNative(path, 0, 1, 0x02200000);
        try
        {
            var attributes = Attributes(handle);
            if ((attributes & FileAttributes.ReparsePoint) != 0 || (attributes & FileAttributes.Directory) == 0)
                throw new InvalidDataException("清理路径含目录链接或非目录，保留该路径。");
            _directories.Add(path, handle);
        }
        catch { handle.Dispose(); throw; }
    }
    public static FileStream OpenReadFile(string path)
    {
        var handle = OpenNative(path, 0x80000000, 1, 0x00200000);
        try
        {
            if ((Attributes(handle) & (FileAttributes.ReparsePoint | FileAttributes.Directory)) != 0)
                throw new InvalidDataException("自有文件是文件链接或目录，保留该路径。");
            return new FileStream(handle, FileAccess.Read);
        }
        catch { handle.Dispose(); throw; }
    }
    public void ReleaseDirectory(string path)
    { if (_directories.Remove(Path.GetFullPath(path), out var handle)) handle.Dispose(); }
    public static void DeleteVerifiedFile(string path, long expectedLength, DateTime expectedWriteTime)
    {
        using var handle = OpenNative(path, 0x00010080, 3, 0x00200000);
        if (!GetFileInformationByHandle(handle, out var info)) throw new Win32Exception(Marshal.GetLastWin32Error());
        if (((FileAttributes)info.Attributes & (FileAttributes.ReparsePoint | FileAttributes.Directory)) != 0)
            throw new InvalidDataException("自有文件已变为链接或目录，保留该路径。");
        var length = ((long)info.FileSizeHigh << 32) | info.FileSizeLow;
        var writeTime = DateTime.FromFileTimeUtc(((long)(uint)info.LastWriteTime.dwHighDateTime << 32) | (uint)info.LastWriteTime.dwLowDateTime);
        if (length != expectedLength || writeTime != expectedWriteTime) throw new InvalidOperationException("自有文件在预览后改变，保留该文件。");
        MarkForDeletion(handle);
    }
    public static void DeleteVerifiedReceipt(string path, string expectedDigest)
    {
        using var handle = OpenNative(path, 0x80010000, 3, 0x00200000);
        if ((Attributes(handle) & (FileAttributes.ReparsePoint | FileAttributes.Directory)) != 0)
            throw new InvalidDataException("数据收据是链接或目录，保留。");
        using var stream = new FileStream(handle, FileAccess.Read);
        if (stream.Length > 65536 || Convert.ToHexString(SHA256.HashData(stream)) != expectedDigest)
            throw new InvalidOperationException("数据收据已改变，保留登记。");
        MarkForDeletion(handle);
    }
    private static void MarkForDeletion(SafeFileHandle handle)
    {
        var disposition = new FileDisposition { Delete = true };
        if (!SetFileInformationByHandle(handle, 4, ref disposition, Marshal.SizeOf<FileDisposition>()))
            throw new Win32Exception(Marshal.GetLastWin32Error(), "自有文件未能移除，已保留。");
    }
    private static SafeFileHandle OpenNative(string path, uint access, uint share, uint flags)
    {
        var handle = CreateFile(path, access, share, 0, 3, flags, 0);
        if (!handle.IsInvalid) return handle;
        var error = Marshal.GetLastWin32Error(); handle.Dispose();
        throw new Win32Exception(error, "无法安全打开清理路径；数据已保留。");
    }
    private static FileAttributes Attributes(SafeFileHandle handle)
    {
        if (!GetFileInformationByHandle(handle, out var info)) throw new Win32Exception(Marshal.GetLastWin32Error());
        return (FileAttributes)info.Attributes;
    }
    public void Dispose() { foreach (var handle in _directories.Values.Reverse()) handle.Dispose(); _directories.Clear(); }
    [StructLayout(LayoutKind.Sequential)] private struct FileInformation
    {
        public uint Attributes; public System.Runtime.InteropServices.ComTypes.FILETIME CreationTime;
        public System.Runtime.InteropServices.ComTypes.FILETIME LastAccessTime; public System.Runtime.InteropServices.ComTypes.FILETIME LastWriteTime;
        public uint VolumeSerialNumber, FileSizeHigh, FileSizeLow, NumberOfLinks, FileIndexHigh, FileIndexLow;
    }
    [DllImport("kernel32.dll", EntryPoint = "CreateFileW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFile(string path, uint access, uint share, nint security, uint disposition, uint flags, nint template);
    [DllImport("kernel32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetFileInformationByHandle(SafeFileHandle handle, out FileInformation information);
    [StructLayout(LayoutKind.Sequential)] private struct FileDisposition { [MarshalAs(UnmanagedType.Bool)] public bool Delete; }
    [DllImport("kernel32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetFileInformationByHandle(SafeFileHandle handle, int informationClass, ref FileDisposition information, int size);
}

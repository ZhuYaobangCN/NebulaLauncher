using System.ComponentModel;
using System.Runtime.InteropServices;
using NebulaLauncher.Infrastructure.Windows.Interop;
using NebulaLauncher.Infrastructure.Windows.Shell;

namespace NebulaLauncher.Infrastructure.Windows.Maintenance;

public sealed record InstallationShortcutMetadata(string TargetPath, string Arguments, string? ApplicationId);
public sealed record InstallationEntryCleanupResult(bool RemovedStartupEntry, IReadOnlyList<string> RemovedShortcuts, IReadOnlyList<string> Warnings);

public interface IInstallationEntryPlatform
{
    string ProgramsDirectory { get; }
    string? ReadStartupCommand();
    void RemoveStartupCommand(string expectedCommand);
    Task<InstallationShortcutMetadata?> ReadShortcutAsync(string path, CancellationToken cancellationToken);
}

public sealed class WindowsInstallationEntryPlatform : IInstallationEntryPlatform, IDisposable
{
    private readonly ShellStaWorker _worker = new();
    private readonly WindowsAutoStartEntryStore _startup = new();
    public string ProgramsDirectory => Environment.GetFolderPath(Environment.SpecialFolder.Programs);
    public string? ReadStartupCommand() => _startup.Read();
    public void RemoveStartupCommand(string expectedCommand)
    {
        if (_startup.Read() != expectedCommand) throw new InvalidOperationException("登录启动项已被外部修改，保留该项。");
        _startup.Remove();
    }
    public Task<InstallationShortcutMetadata?> ReadShortcutAsync(string path, CancellationToken cancellationToken) =>
        _worker.RunAsync<InstallationShortcutMetadata?>(() =>
        {
            if (!File.Exists(path)) return null;
            var metadata = WindowsShortcutInspector.Read(path);
            return new(metadata.TargetPath, metadata.Arguments, WindowsTaskbarEntryStore.ReadApplicationId(path));
        }, cancellationToken);
    public void Dispose() => _worker.Dispose();
}

/// <summary>Preserving user data still removes only current-user entries whose target and data-root identity match this installation.</summary>
public sealed class InstallationEntryCleanup(InstallationOwnershipStore ownership, IInstallationEntryPlatform? platform = null)
{
    public async Task<InstallationEntryCleanupResult> ExecuteAsync(OwnedDataCleanupPlan plan, MaintenanceCleanupProof proof, CancellationToken cancellationToken = default)
    {
        ownership.RequireOrdinaryUser();
        if (!proof.IsOriginalUserNonElevated || !proof.ProcessesExited || !proof.UninstallSucceeded ||
            plan.OwnerSid != ownership.User.OwnerSid || proof.OwnerSid is not null && proof.OwnerSid != ownership.User.OwnerSid)
            throw new InvalidOperationException("尚未确认原用户、正常退出或卸载成功；启动入口保持不变。");
        cancellationToken.ThrowIfCancellationRequested();
        var executable = InstallationOwnershipStore.NormalizeExecutable(plan.ExecutablePath);
        var verified = ownership.GetOwnedDataRoots(executable);
        var registered = verified.Roots.ToDictionary(root => root.DataRoot, StringComparer.OrdinalIgnoreCase);
        var roots = plan.Roots.Where(entry => registered.TryGetValue(entry.Ownership.DataRoot, out var current) &&
            current.ReceiptDigest == entry.Ownership.ReceiptDigest).Select(entry => entry.Ownership.DataRoot).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var warnings = verified.Warnings.ToList(); var removed = new List<string>(); var startupRemoved = false;
        if (roots.Count == 0) return new(false, removed, [.. warnings, "没有可确认的数据目录归属，保留用户启动入口。"]);
        using var native = platform is null ? new WindowsInstallationEntryPlatform() : null;
        var entries = platform ?? native!;
        try
        {
            var command = entries.ReadStartupCommand();
            if (command is not null)
            {
                if (IsOwnedStartup(command, executable, roots))
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    entries.RemoveStartupCommand(command);
                    startupRemoved = entries.ReadStartupCommand() is null;
                    if (!startupRemoved) warnings.Add("登录启动项未能确认已移除，保留现状。");
                }
                else warnings.Add("登录启动项指向其他程序、安装或数据目录，已保留。");
            }
        }
        catch (Exception exception) when (InstallationOwnershipStore.IsStorageFailure(exception)) { warnings.Add("登录启动项已保留：" + exception.Message); }
        var directory = Path.Combine(entries.ProgramsDirectory, "Nebula Launcher");
        if (!Directory.Exists(directory)) return new(startupRemoved, removed, warnings);
        try
        {
            using var paths = OwnedDataPathLease.Open(directory);
            foreach (var path in Directory.EnumerateFiles(directory, "*.lnk", SearchOption.TopDirectoryOnly))
            {
                cancellationToken.ThrowIfCancellationRequested();
                try
                {
                    var info = new FileInfo(path);
                    if ((info.Attributes & (FileAttributes.ReparsePoint | FileAttributes.Directory)) != 0 || info.Length > 1048576) continue;
                    var length = info.Length; var lastWrite = info.LastWriteTimeUtc;
                    var metadata = await entries.ReadShortcutAsync(path, cancellationToken).ConfigureAwait(false);
                    if (metadata is null || !IsOwnedShortcut(metadata, executable, roots)) continue;
                    // Metadata inspection never resolves or runs the target program. Revalidate the exact file before deletion.
                    OwnedDataPathLease.DeleteVerifiedFile(path, length, lastWrite); removed.Add(path);
                }
                catch (Exception exception) when (InstallationOwnershipStore.IsStorageFailure(exception) || exception is COMException)
                { warnings.Add("开始菜单入口已保留：" + exception.Message); }
            }
        }
        catch (Exception exception) when (InstallationOwnershipStore.IsStorageFailure(exception)) { warnings.Add("开始菜单入口目录已保留：" + exception.Message); }
        return new(startupRemoved, removed, warnings);
    }

    private static bool IsOwnedStartup(string command, string executable, IReadOnlySet<string> roots)
    {
        try
        {
            var arguments = ParseCommandLine(command);
            return arguments.Length == 4 && arguments[1] == "--background" && arguments[2] == "--data-dir" &&
                InstallationOwnershipStore.NormalizeExecutable(arguments[0]).Equals(executable, StringComparison.OrdinalIgnoreCase) &&
                roots.Contains(InstallationOwnershipStore.NormalizeDataRoot(arguments[3]));
        }
        catch (Exception exception) when (InstallationOwnershipStore.IsStorageFailure(exception)) { return false; }
    }
    private static bool IsOwnedShortcut(InstallationShortcutMetadata metadata, string executable, IReadOnlySet<string> roots)
    {
        try
        {
            if (!InstallationOwnershipStore.NormalizeExecutable(metadata.TargetPath).Equals(executable, StringComparison.OrdinalIgnoreCase)) return false;
            var arguments = ParseCommandLine("fixture.exe " + metadata.Arguments);
            if (arguments.Length != 3 || arguments[1] != "--data-dir") return false;
            var root = InstallationOwnershipStore.NormalizeDataRoot(arguments[2]);
            return roots.Contains(root) && metadata.ApplicationId == WindowsTaskbarIdentity.CreateApplicationId(root);
        }
        catch (Exception exception) when (InstallationOwnershipStore.IsStorageFailure(exception)) { return false; }
    }
    private static string[] ParseCommandLine(string command)
    {
        if (command.Length is 0 or > 32768 || command.Any(char.IsControl)) throw new InvalidDataException("入口命令格式不符。");
        var pointer = CommandLineToArgv(command, out var count);
        if (pointer == 0) throw new Win32Exception(Marshal.GetLastWin32Error());
        try
        {
            if (count is < 1 or > 16) throw new InvalidDataException("入口参数数量异常。");
            var result = new string[count];
            for (var i = 0; i < count; i++) result[i] = Marshal.PtrToStringUni(Marshal.ReadIntPtr(pointer, i * IntPtr.Size)) ?? "";
            return result;
        }
        finally { _ = LocalFree(pointer); }
    }
    [DllImport("shell32.dll", EntryPoint = "CommandLineToArgvW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern nint CommandLineToArgv(string command, out int count);
    [DllImport("kernel32.dll")] private static extern nint LocalFree(nint memory);
}

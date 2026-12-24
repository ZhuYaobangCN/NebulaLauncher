using System.ComponentModel;
using System.Diagnostics;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Win32.SafeHandles;
using NebulaLauncher.Infrastructure.Windows.Maintenance;
using Forms = System.Windows.Forms;

namespace NebulaLauncher.Maintenance;

internal static class Program
{
    private const string WorkerPrefix = "NebulaLauncher-Uninstall-";
    private static readonly MaintenanceProcessCoordinator Processes = new(new WindowsInstallationProcesses());

    [STAThread]
    private static int Main(string[] args)
    {
        try
        {
            ApplicationConfiguration.Initialize();
            var request = MaintenanceArguments.Parse(args);
            return request.Mode switch
            {
                "--guard-install" => GuardInstall(request).GetAwaiter().GetResult(),
                "--check-empty" => CheckEmpty(request),
                "--uninstall" => StartUninstall().GetAwaiter().GetResult(),
                "--uninstall-worker" => UninstallWorker(request).GetAwaiter().GetResult(),
                _ => 2
            };
        }
        catch (Exception exception)
        {
            if (args.FirstOrDefault() != "--check-empty") Show("操作已停止。\n" + exception.Message, error: true);
            return 2;
        }
    }

    private static int CheckEmpty(MaintenanceArguments request)
    {
        if (request.Values.ContainsKey("--require-maintenance-gate") && !WindowsMaintenanceGate.TryVerifyHeld(request.Executable, out _)) return 3;
        if (request.Values.TryGetValue("--expected-gate", out var expected) && expected != WindowsMaintenanceGate.GetMutexName(request.Executable)) return 3;
        return Processes.CheckEmpty(request.Executable).Success ? 0 : 4;
    }

    private static async Task<int> GuardInstall(MaintenanceArguments request)
    {
        var nonce = request.Nonce;
        using var channel = new InstallGuardChannel(nonce, request.ParentId);
        using var lifetime = new CancellationTokenSource(TimeSpan.FromMinutes(60));
        WindowsMaintenanceGate? gate = null;
        try
        {
            using (var connection = new CancellationTokenSource(TimeSpan.FromSeconds(45)))
                await channel.ConnectAsync(connection.Token).ConfigureAwait(false);
            if (!WindowsMaintenanceGate.TryAcquire(request.Executable, out gate, out var error)) throw new InvalidOperationException(error);
            var prepared = await Processes.PrepareAsync(request.Executable, lifetime.Token).ConfigureAwait(false);
            if (!prepared.Success) throw new InvalidOperationException(string.Join("\n", prepared.Warnings));
            using (var write = new CancellationTokenSource(TimeSpan.FromSeconds(5)))
                await channel.WriteAsync(InstallationUserContext.Capture().IsElevated
                    ? InstallGuardChannel.ReadyElevated : InstallGuardChannel.ReadyOriginalUser, write.Token).ConfigureAwait(false);
            await channel.WaitForReleaseAsync(lifetime.Token).ConfigureAwait(false);
            return 0;
        }
        catch (Exception)
        {
            try
            {
                using var write = new CancellationTokenSource(TimeSpan.FromSeconds(2));
                await channel.WriteAsync(InstallGuardChannel.Failed, write.Token).ConfigureAwait(false);
            }
            catch (Exception) { /* Setup has disconnected or never connected; its bounded wait reports failure. */ }
            return 5;
        }
        finally { gate?.Dispose(); }
    }

    private static async Task<int> StartUninstall()
    {
        var source = Environment.ProcessPath ?? throw new InvalidOperationException("无法确定维护程序位置。");
        var product = InstalledProduct.Read(Path.Combine(Path.GetDirectoryName(source)!, "NebulaLauncher.App.exe"));
        if (!source.Equals(Path.Combine(product.Directory, "NebulaLauncher.Maintenance.exe"), StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("请使用安装目录内的卸载入口。");
        var user = InstallationUserContext.Capture();
        var keep = ConfirmUninstall(user.IsElevated);
        if (keep is null) return 0;
        var nonce = Guid.NewGuid().ToString("N");
        var temporary = Path.Combine(Path.GetTempPath(), WorkerPrefix + nonce);
        InstalledProduct.CheckAncestors(Path.GetTempPath());
        if (Directory.Exists(temporary)) throw new IOException("临时维护目录已存在。");
        Directory.CreateDirectory(temporary);
        var workerPath = Path.Combine(temporary, "NebulaLauncher.Maintenance.exe");
        File.Copy(source, workerPath, overwrite: false);
        if (!HashFile(source).SequenceEqual(HashFile(workerPath))) throw new IOException("维护程序复制校验失败。");
        using var server = new NamedPipeServerStream(WorkerPrefix + nonce, PipeDirection.InOut, 1,
            PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        var start = new ProcessStartInfo(workerPath) { UseShellExecute = false, CreateNoWindow = true };
        foreach (var value in new[] { "--uninstall-worker", "--install-exe", product.Executable, "--parent-pid", Environment.ProcessId.ToString(),
            "--owner-sid", user.OwnerSid, "--keep-data", keep.Value ? "true" : "false", "--nonce", nonce }) start.ArgumentList.Add(value);
        start.Environment["DOTNET_BUNDLE_EXTRACT_BASE_DIR"] = Path.Combine(temporary, "bundle");
        using var worker = Process.Start(start) ?? throw new IOException("维护子进程未启动。");
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        await server.WaitForConnectionAsync(timeout.Token).ConfigureAwait(false);
        if (!GetNamedPipeClientProcessId(server.SafePipeHandle, out var client) || client != worker.Id)
            throw new IOException("维护子进程身份校验失败。");
        await server.WriteAsync(new byte[] { 1 }, timeout.Token).ConfigureAwait(false);
        await server.FlushAsync(timeout.Token).ConfigureAwait(false);
        return 0; // Worker waits for this executable to close before uninstalling it.
    }

    private static async Task<int> UninstallWorker(MaintenanceArguments request)
    {
        var user = InstallationUserContext.Capture();
        if (request.Required("--owner-sid") != user.OwnerSid) throw new InvalidOperationException("维护用户发生变化，已保留数据。");
        var ownExe = Environment.ProcessPath!;
        var temporary = Path.GetDirectoryName(ownExe)!;
        if (!temporary.Equals(Path.Combine(Path.GetTempPath(), WorkerPrefix + request.Nonce), StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("维护子进程位置无效。");
        InstalledProduct.CheckAncestors(temporary);
        var product = InstalledProduct.Read(request.Executable);
        using var parent = Process.GetProcessById(request.ParentId);
        _ = parent.Handle;
        if (!parent.MainModule!.FileName.Equals(Path.Combine(product.Directory, "NebulaLauncher.Maintenance.exe"), StringComparison.OrdinalIgnoreCase) ||
            !HashFile(parent.MainModule.FileName).SequenceEqual(HashFile(ownExe))) throw new InvalidOperationException("卸载入口身份校验失败。");
        using var pipe = new NamedPipeClientStream(".", WorkerPrefix + request.Nonce, PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        await pipe.ConnectAsync(timeout.Token).ConfigureAwait(false);
        if (!GetNamedPipeServerProcessId(pipe.SafePipeHandle, out var server) || server != parent.Id)
            throw new InvalidOperationException("卸载入口连接无效。");
        var ack = new byte[1];
        if (await pipe.ReadAsync(ack, timeout.Token).ConfigureAwait(false) != 1 || ack[0] != 1) throw new InvalidOperationException("卸载未获确认。");
        await parent.WaitForExitAsync(timeout.Token).ConfigureAwait(false);
        try
        {
            if (!WindowsMaintenanceGate.TryAcquire(product.Executable, out var gate, out var error)) throw new InvalidOperationException(error);
            using (gate)
            {
                var prepared = await Processes.PrepareAsync(product.Executable).ConfigureAwait(false);
                if (!prepared.Success) throw new InvalidOperationException(string.Join("\n", prepared.Warnings));
                var ownership = new InstallationOwnershipStore();
                var cleanup = new OwnedDataCleanup(ownership);
                var plan = user.IsElevated ? null : cleanup.CreatePlan(product.Executable, request.KeepData);
                var start = new ProcessStartInfo(product.Uninstaller) { UseShellExecute = true, Verb = "runas" };
                foreach (var value in new[] { "/SILENT", "/SUPPRESSMSGBOXES", "/NORESTART",
                    "/MaintenanceGate=" + WindowsMaintenanceGate.GetMutexName(product.Executable),
                    "/MaintenanceWorker=" + Environment.ProcessId, "/MaintenanceNonce=" + request.Nonce }) start.ArgumentList.Add(value);
                Process? uninstaller;
                try { uninstaller = Process.Start(start); }
                catch (Win32Exception exception) when (exception.NativeErrorCode == 1223) { return 0; }
                using (uninstaller)
                {
                    if (uninstaller is null) throw new IOException("卸载程序未启动，用户数据保持不变。");
                    await uninstaller.WaitForExitAsync().ConfigureAwait(false);
                    var deletionDeadline = Stopwatch.StartNew();
                    while ((File.Exists(product.Executable) || File.Exists(product.Uninstaller)) && deletionDeadline.Elapsed < TimeSpan.FromSeconds(10))
                        await Task.Delay(100).ConfigureAwait(false);
                    var removed = !File.Exists(product.Executable) && !File.Exists(product.Uninstaller);
                    var empty = Processes.CheckEmpty(product.Executable).Success;
                    if (uninstaller.ExitCode != 0 || !removed || !empty)
                        throw new InvalidOperationException("安装文件未能完整卸载或仍有运行实例；用户数据与入口保持不变。");
                    if (!UninstallCompletion.MayCleanUserData(true, user.IsElevated, uninstaller.ExitCode, removed, empty))
                    { Show("安装文件已移除。此次维护使用管理员身份，用户数据和个人入口已保留。"); return 0; }
                    var proof = new MaintenanceCleanupProof(true, true, true, user.OwnerSid);
                    using var entryDeadline = new CancellationTokenSource(TimeSpan.FromSeconds(30));
                    var entries = await new InstallationEntryCleanup(ownership).ExecuteAsync(plan!, proof, entryDeadline.Token).WaitAsync(entryDeadline.Token).ConfigureAwait(false);
                    var data = cleanup.Execute(plan!, proof);
                    var warnings = entries.Warnings.Concat(data.Warnings).Distinct().ToArray();
                    Show((request.KeepData ? "卸载完成，已保留用户数据。" : "卸载完成，已清理可确认归属的用户数据。") +
                        (warnings.Length == 0 ? "" : "\n\n" + string.Join("\n", warnings.Take(8))));
                    return 0;
                }
            }
        }
        finally { ScheduleTemporaryCleanup(temporary, request.Nonce); }
    }

    private static bool? ConfirmUninstall(bool elevated)
    {
        using var dialog = new UninstallConfirmationDialog(elevated);
        return dialog.ShowDialog() == Forms.DialogResult.OK ? dialog.KeepUserData : null;
    }

    private static byte[] HashFile(string path) { using var file = File.OpenRead(path); return SHA256.HashData(file); }
    private static void Show(string message, bool error = false) => Forms.MessageBox.Show(message, "星云启动器",
        Forms.MessageBoxButtons.OK, error ? Forms.MessageBoxIcon.Warning : Forms.MessageBoxIcon.Information);

    private static void ScheduleTemporaryCleanup(string temporary, string nonce)
    {
        // Only this nonce-named, freshly created helper workspace is eligible; no installation/user-data path is passed to the shell.
        var expected = Path.Combine(Path.GetTempPath(), WorkerPrefix + nonce);
        if (!Path.GetFullPath(temporary).Equals(Path.GetFullPath(expected), StringComparison.OrdinalIgnoreCase)) return;
        var script = MaintenanceTemporaryCleanup.GeneratePowerShellScript(temporary, nonce, Environment.ProcessId);
        var start = new ProcessStartInfo(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "WindowsPowerShell", "v1.0", "powershell.exe"))
        { UseShellExecute = true, WindowStyle = ProcessWindowStyle.Hidden };
        foreach (var value in new[] { "-NoProfile", "-NonInteractive", "-EncodedCommand", Convert.ToBase64String(Encoding.Unicode.GetBytes(script)) }) start.ArgumentList.Add(value);
        try { Process.Start(start)?.Dispose(); }
        catch (Exception exception) when (exception is Win32Exception or IOException) { /* Temporary files are retained on cleanup failure. */ }
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)] private static extern bool GetNamedPipeServerProcessId(SafePipeHandle pipe, out uint processId);
    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)] private static extern bool GetNamedPipeClientProcessId(SafePipeHandle pipe, out uint processId);
}

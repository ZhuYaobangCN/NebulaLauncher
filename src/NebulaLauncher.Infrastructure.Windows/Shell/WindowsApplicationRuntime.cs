using System.Runtime.InteropServices;
using System.ComponentModel;
using System.Diagnostics;
using System.Text;
using NebulaLauncher.Application.Contracts;
using NebulaLauncher.Application.Catalog;
using NebulaLauncher.Core.Models;
using NebulaLauncher.Infrastructure.Windows.Input;

namespace NebulaLauncher.Infrastructure.Windows.Shell;

public sealed class WindowsApplicationRuntime(ShellStaWorker worker, string launchDirectory,
    Func<IReadOnlyList<ApplicationWindow>>? readWindows = null,
    Func<IReadOnlySet<string>>? readProcessPaths = null) : IApplicationRuntime, IDisposable
{
    private readonly WindowsApplicationInputResolver _resolver = new(worker);
    private readonly List<string> _temporaryLinks = [];

    public Task<PreparedApplication> PrepareAsync(LauncherItem item, AppLaunchOptions options, CancellationToken cancellationToken) =>
        worker.RunAsync(() => Prepare(item, options), cancellationToken);

    private PreparedApplication Prepare(LauncherItem item, AppLaunchOptions options)
    {
        options.Validate();
        var target = item.Target;
        if (RegisteredApplicationIdentity.TryGetAppId(target, out _))
        {
            if (options.RunAsAdministrator || options.WorkingDirectory is not null)
                throw new InvalidOperationException("Windows 已注册应用由系统启动，不支持管理员方式或工作目录覆盖。");
            target = target with { Arguments = options.Arguments ?? target.Arguments };
            return new(item with { Target = target }, null); // Never associate a Shell entrance with Explorer or a versioned package EXE.
        }
        if (target.Kind is LaunchTargetKind.Shortcut or LaunchTargetKind.Executable && !File.Exists(target.Value))
            throw new FileNotFoundException("启动入口已移动或不存在，请重新导入快捷方式。", target.Value);
        string? executable = null;
        if (target.Kind == LaunchTargetKind.Shortcut)
        {
            // Advertised Shell links may have no filesystem target. Keep Shell execution when no override needs resolution.
            if (WindowsShortcutInspector.Read(target.Value).TargetPath.Length == 0 && options.Arguments is null && options.WorkingDirectory is null)
                return new(item with { Target = target with { RunAsAdministrator = options.RunAsAdministrator } }, null);
            var metadata = ManagedShortcutImporter.ResolveTarget(target.Value);
            if (Path.GetExtension(metadata.TargetPath).Equals(".exe", StringComparison.OrdinalIgnoreCase)) executable = Path.GetFullPath(metadata.TargetPath);
            if (options.Arguments is not null || options.WorkingDirectory is not null)
            {
                if (!Path.GetExtension(target.Value).Equals(".lnk", StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("此协议入口不支持参数覆盖；请直接导入对应程序。");
                metadata = metadata with { Arguments = options.Arguments ?? metadata.Arguments, WorkingDirectory = options.WorkingDirectory ?? metadata.WorkingDirectory };
                ValidateDirectory(metadata.WorkingDirectory);
                Directory.CreateDirectory(launchDirectory);
                var temporary = Path.Combine(launchDirectory, Guid.NewGuid().ToString("N") + ".lnk");
                WindowsShortcutInspector.CreateLink(temporary, metadata, target.Value);
                _temporaryLinks.Add(temporary);
                target = target with { Value = temporary };
            }
        }
        else
        {
            if (target.Kind == LaunchTargetKind.Executable && Path.GetExtension(target.Value).Equals(".exe", StringComparison.OrdinalIgnoreCase)) executable = Path.GetFullPath(target.Value);
            if (target.Kind == LaunchTargetKind.ShellItem && Path.IsPathFullyQualified(target.Value) && !File.Exists(target.Value) && !Directory.Exists(target.Value))
                throw new FileNotFoundException("目标文件或文件夹已移动或不存在。", target.Value);
            target = target with { Arguments = options.Arguments ?? target.Arguments, WorkingDirectory = options.WorkingDirectory ?? target.WorkingDirectory };
            ValidateDirectory(target.WorkingDirectory);
        }
        return new(item with { Target = target with { RunAsAdministrator = options.RunAsAdministrator } }, executable);
    }

    private static void ValidateDirectory(string? path)
    {
        if (!string.IsNullOrEmpty(path) && (!Path.IsPathFullyQualified(path) || !Directory.Exists(path)))
            throw new DirectoryNotFoundException("工作目录不存在，请在应用设置中检查路径。");
    }

    public Task<IReadOnlyList<ApplicationWindow>> FindWindowsAsync(string executablePath, CancellationToken cancellationToken) =>
        Task.Run<IReadOnlyList<ApplicationWindow>>(() => (readWindows?.Invoke() ?? EnumerateWindows()).Where(w => string.Equals(w.ExecutablePath, executablePath, StringComparison.OrdinalIgnoreCase)).ToArray(), cancellationToken);

    public async Task<IReadOnlySet<string>> RunningItemsAsync(IReadOnlyList<LauncherItem> items, CancellationToken cancellationToken)
    {
        var states = await InspectItemsAsync(items, cancellationToken);
        return states.Where(pair => pair.Value.IsRunning).Select(pair => pair.Key).ToHashSet(StringComparer.Ordinal);
    }

    public async Task<IReadOnlyDictionary<string, ApplicationRuntimePresence>> InspectItemsAsync(IReadOnlyList<LauncherItem> items, CancellationToken cancellationToken)
    {
        var snapshot = await Task.Run(() => (Windows: readWindows?.Invoke() ?? EnumerateWindows(),
            Processes: readProcessPaths?.Invoke() ?? ProcessPaths()), cancellationToken);
        var windows = snapshot.Windows.GroupBy(w => w.ExecutablePath, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.Count(), StringComparer.OrdinalIgnoreCase);
        var processes = snapshot.Processes.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var result = new Dictionary<string, ApplicationRuntimePresence>(StringComparer.Ordinal);
        foreach (var item in items)
        {
            cancellationToken.ThrowIfCancellationRequested();
            string? path = null;
            try { path = await _resolver.ResolveExecutableAsync(item, cancellationToken); }
            catch (Exception exception) when (exception is not OperationCanceledException) { /* Unresolved entrances remain usable through Shell. */ }
            result[item.Id] = new(path, path is null ? 0 : windows.GetValueOrDefault(path), path is not null && processes.Contains(path));
        }
        return result;
    }

    private static IReadOnlySet<string> ProcessPaths()
    {
        var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var process in Process.GetProcesses())
        {
            using (process)
                if (ProcessPath((uint)process.Id) is { } path) paths.Add(path);
        }
        return paths;
    }

    public Task<IReadOnlyList<string>> MissingShortcutsAsync(IReadOnlyList<LauncherItem> items, CancellationToken cancellationToken) =>
        Task.Run<IReadOnlyList<string>>(() => items.Where(i => i.Target.Kind == LaunchTargetKind.Shortcut && !File.Exists(i.Target.Value)).Select(i => i.Name).Distinct().ToArray(), cancellationToken);

    public bool TryActivate(ApplicationWindow window)
    {
        if (!long.TryParse(window.Token, out var token)) return false;
        var handle = (nint)token;
        GetWindowThreadProcessId(handle, out var processId);
        if (!IsWindowVisible(handle) || processId != window.ProcessId || !string.Equals(ProcessPath(processId), window.ExecutablePath, StringComparison.OrdinalIgnoreCase)) return false;
        if (IsIconic(handle)) ShowWindow(handle, 9);
        return SetForegroundWindow(handle);
    }

    private static IReadOnlyList<ApplicationWindow> EnumerateWindows()
    {
        var windows = new List<ApplicationWindow>();
        var enumerated = EnumWindows((handle, _) =>
        {
            if (!IsWindowVisible(handle) || GetWindow(handle, 4) != 0 || GetWindowTextLength(handle) == 0) return true;
            if (DwmGetWindowAttribute(handle, 14, out var cloaked, sizeof(int)) == 0 && cloaked != 0) return true;
            GetWindowThreadProcessId(handle, out var id);
            if (ProcessPath(id) is not { } path) return true;
            var title = new StringBuilder(Math.Min(4096, GetWindowTextLength(handle) + 1));
            GetWindowText(handle, title, title.Capacity);
            windows.Add(new(handle.ToInt64().ToString(), title.ToString(), path, id));
            return true;
        }, 0);
        if (!enumerated) throw new Win32Exception(Marshal.GetLastWin32Error(), "无法读取桌面窗口；为避免误开新实例，本次启动已停止。");
        return windows;
    }

    private static string? ProcessPath(uint id)
    {
        var process = OpenProcess(0x1000, false, id);
        if (process == 0) return null;
        try { var path = new StringBuilder(32768); var length = path.Capacity; return QueryFullProcessImageName(process, 0, path, ref length) ? path.ToString() : null; }
        finally { CloseHandle(process); }
    }

    public void Dispose()
    {
        foreach (var file in _temporaryLinks) try { File.Delete(file); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        _temporaryLinks.Clear();
    }
    private delegate bool EnumCallback(nint window, nint state);
    [DllImport("user32.dll", SetLastError = true)] private static extern bool EnumWindows(EnumCallback callback, nint state);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(nint window);
    [DllImport("user32.dll")] private static extern bool IsIconic(nint window);
    [DllImport("user32.dll")] private static extern bool ShowWindow(nint window, int command);
    [DllImport("user32.dll")] private static extern bool SetForegroundWindow(nint window);
    [DllImport("user32.dll")] private static extern nint GetWindow(nint window, uint command);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(nint window, out uint processId);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowText(nint window, StringBuilder text, int length);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowTextLength(nint window);
    [DllImport("dwmapi.dll")] private static extern int DwmGetWindowAttribute(nint window, uint attribute, out int value, int size);
    [DllImport("kernel32.dll")] private static extern nint OpenProcess(uint access, bool inherit, uint id);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern bool QueryFullProcessImageName(nint process, uint flags, StringBuilder path, ref int size);
    [DllImport("kernel32.dll")] private static extern bool CloseHandle(nint handle);
}

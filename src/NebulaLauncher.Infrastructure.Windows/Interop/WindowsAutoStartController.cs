using Microsoft.Win32;
using NebulaLauncher.Application.Contracts;

namespace NebulaLauncher.Infrastructure.Windows.Interop;

public interface IAutoStartEntryStore
{
    string? Read();
    void Write(string command);
    void Remove();
}

public sealed class WindowsAutoStartEntryStore : IAutoStartEntryStore
{
    private const string KeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ValueName = "NebulaLauncher";
    public string? Read()
    {
        using var key = Registry.CurrentUser.OpenSubKey(KeyPath);
        var value = key?.GetValue(ValueName, null, RegistryValueOptions.DoNotExpandEnvironmentNames);
        return value is null or string ? (string?)value : throw new InvalidDataException("当前自启动项不是命令字符串，保留原项。");
    }
    public void Write(string command) { using var key = Registry.CurrentUser.CreateSubKey(KeyPath); key.SetValue(ValueName, command, RegistryValueKind.String); }
    public void Remove() { using var key = Registry.CurrentUser.OpenSubKey(KeyPath, writable: true); key?.DeleteValue(ValueName, throwOnMissingValue: false); }
}

public sealed class WindowsAutoStartController : IAutoStartController
{
    private readonly IAutoStartEntryStore _entries;
    public string Command { get; }
    public WindowsAutoStartController(string executablePath, string dataRoot, IAutoStartEntryStore? entries = null)
    {
        if (!Path.IsPathFullyQualified(executablePath) || !Path.GetFileName(executablePath).Equals("NebulaLauncher.App.exe", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("请使用构建生成的 NebulaLauncher.App.exe 设置登录自启动。");
        Command = Quote(Path.GetFullPath(executablePath)) + " --background --data-dir " + Quote(Path.GetFullPath(dataRoot));
        if (Command.Length > 260) throw new ArgumentException("自启动命令超过 Windows Run 项的 260 字符限制，请将程序和数据目录移到较短的路径。");
        _entries = entries ?? new WindowsAutoStartEntryStore();
    }

    public AutoStartState Read()
    {
        var existing = _entries.Read();
        if (existing is null) return new(false, false, true, "已关闭。启用后在登录时进入托盘，通过快捷键呼出。");
        var current = string.Equals(existing, Command, StringComparison.Ordinal);
        var recognized = IsLauncherCommand(existing);
        return new(recognized, current, recognized, current ? "已启用：登录后在托盘后台运行。" : recognized
            ? "已启用，但登记的是另一位置或数据目录；应用设置可更新为当前程序。" : "自启动项包含非本程序的命令，保留原项，无法在这里修改。", existing);
    }

    public Task<AutoStartState> SetEnabledAsync(bool enabled, AutoStartState expected, CancellationToken cancellationToken) => Task.Run(() =>
    {
        cancellationToken.ThrowIfCancellationRequested();
        var state = Read();
        if (!state.CanConfigure || state.Command != expected.Command) throw new InvalidOperationException("自启动项已被外部修改，请重新打开设置后再试。");
        if (enabled) _entries.Write(Command); else if (state.Command is not null) _entries.Remove();
        var saved = Read();
        if (saved.Enabled != enabled || enabled && !saved.IsCurrentCommand) throw new IOException("自启动项未按预期保存，请检查系统权限或外部设置。");
        return saved;
    }, cancellationToken);

    private static bool IsLauncherCommand(string command)
    {
        if (!command.StartsWith('"')) return false;
        var end = command.IndexOf('"', 1);
        return end > 1 && Path.GetFileName(command[1..end]).Equals("NebulaLauncher.App.exe", StringComparison.OrdinalIgnoreCase) &&
            (command[(end + 1)..] == " --background" || command[(end + 1)..].StartsWith(" --background ", StringComparison.Ordinal));
    }

    private static string Quote(string path)
    {
        if (path.Any(c => c == '"' || char.IsControl(c))) throw new ArgumentException("自启动路径包含无效字符。");
        // Windows command-line parsing consumes backslashes before the closing quote.
        var trailing = path.Length - path.TrimEnd('\\').Length;
        return "\"" + path + new string('\\', trailing) + "\"";
    }
}

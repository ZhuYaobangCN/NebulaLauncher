using System.Text.RegularExpressions;

namespace NebulaLauncher.Maintenance;

internal sealed record MaintenanceArguments(string Mode, IReadOnlyDictionary<string, string> Values)
{
    internal string Required(string key) => Values.TryGetValue(key, out var value) && value.Length > 0
        ? value : throw new ArgumentException("缺少维护参数：" + key);
    internal int ParentId => int.TryParse(Required("--parent-pid"), out var id) && id > 0 && id != Environment.ProcessId
        ? id : throw new ArgumentException("父进程编号无效。");
    internal string Nonce => Regex.IsMatch(Required("--nonce"), "\\A[0-9a-f]{32}\\z", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)
        ? Required("--nonce") : throw new ArgumentException("维护请求编号无效。");
    internal bool KeepData => Required("--keep-data") switch
        { "true" => true, "false" => false, _ => throw new ArgumentException("数据保留选项无效。") };

    internal static MaintenanceArguments Parse(string[] args)
    {
        if (args.Length == 0) throw new ArgumentException("请从已安装的卸载入口启动维护工具。");
        var allowed = args[0] switch
        {
            "--uninstall" => Array.Empty<string>(),
            "--guard-install" => ["--install-exe", "--parent-pid", "--nonce"],
            "--uninstall-worker" => ["--install-exe", "--parent-pid", "--owner-sid", "--keep-data", "--nonce"],
            "--check-empty" => ["--install-exe", "--require-maintenance-gate", "--expected-gate"],
            _ => throw new ArgumentException("未知维护操作。")
        };
        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        for (var index = 1; index < args.Length; index++)
        {
            var key = args[index];
            if (!allowed.Contains(key) || values.ContainsKey(key)) throw new ArgumentException("维护参数无效或重复。");
            if (key == "--require-maintenance-gate") { values.Add(key, "true"); continue; }
            if (++index >= args.Length || args[index].StartsWith("--", StringComparison.Ordinal) || args[index].Any(char.IsControl))
                throw new ArgumentException("维护参数缺少值或含控制字符。");
            values.Add(key, args[index]);
        }
        var parsed = new MaintenanceArguments(args[0], values);
        if (args[0] != "--uninstall") _ = parsed.Executable;
        if (args[0] is "--guard-install" or "--uninstall-worker") { _ = parsed.ParentId; _ = parsed.Nonce; }
        if (args[0] == "--uninstall-worker") { _ = parsed.KeepData; _ = parsed.Required("--owner-sid"); }
        return parsed;
    }

    internal string Executable
    {
        get
        {
            var value = Required("--install-exe");
            if (!Path.IsPathFullyQualified(value) || value.StartsWith(@"\\", StringComparison.Ordinal))
                throw new ArgumentException("维护操作需要本机的完整程序路径。");
            var full = Path.GetFullPath(value);
            if (value[2..].Contains(':') || value[3..].Split(new[] { Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar })
                .Any(segment => segment.EndsWith(' ') || segment.EndsWith('.')))
                throw new ArgumentException("维护路径包含 Windows 别名或数据流，操作已停止。");
            if (!Path.GetFileName(full).Equals("NebulaLauncher.App.exe", StringComparison.OrdinalIgnoreCase))
                throw new ArgumentException("维护目标不是星云启动器。");
            return full;
        }
    }
}

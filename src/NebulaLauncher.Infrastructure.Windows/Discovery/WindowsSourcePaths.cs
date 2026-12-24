namespace NebulaLauncher.Infrastructure.Windows.Discovery;

public static class WindowsSourcePaths
{
    public static string Normalize(string path, string? excludedDataRoot = null)
    {
        if (string.IsNullOrWhiteSpace(path)) throw new ArgumentException("请选择扫描目录。", nameof(path));
        var expanded = Environment.ExpandEnvironmentVariables(path.Trim());
        if (!Path.IsPathFullyQualified(expanded)) throw new ArgumentException("扫描目录必须使用完整路径。", nameof(path));
        var fullPath = Canonicalize(expanded);
        if (excludedDataRoot is not null && Contains(Canonicalize(excludedDataRoot), fullPath))
            throw new ArgumentException("不能将启动器自己的数据或快捷方式目录设为扫描来源。", nameof(path));
        if (!Directory.Exists(fullPath)) throw new DirectoryNotFoundException("所选扫描目录不存在或暂时不可用。");
        if (HasReparseAncestor(fullPath)) throw new ArgumentException("请选择实际目录，不能扫描目录链接或重解析点。", nameof(path));
        return fullPath;
    }

    internal static string Canonicalize(string path) => Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));

    internal static bool Contains(string root, string path) =>
        string.Equals(root, path, StringComparison.OrdinalIgnoreCase) ||
        path.StartsWith(Path.EndsInDirectorySeparator(root) ? root : root + Path.DirectorySeparatorChar,
            StringComparison.OrdinalIgnoreCase);

    internal static bool HasReparseAncestor(string path)
    {
        for (var current = path; current is not null; current = Path.GetDirectoryName(current))
        {
            if ((File.Exists(current) || Directory.Exists(current)) &&
                (File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0) return true;
        }
        return false;
    }
}

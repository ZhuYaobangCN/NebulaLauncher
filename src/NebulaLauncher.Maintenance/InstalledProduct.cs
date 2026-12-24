using System.Text.RegularExpressions;

namespace NebulaLauncher.Maintenance;

internal sealed record InstalledProduct(string Directory, string Executable, string Uninstaller)
{
    internal const string ProductId = "66D5BDF7-A82D-4682-B84D-667EBB6C5421";
    internal static InstalledProduct Read(string executable)
    {
        var directory = Path.GetDirectoryName(Path.GetFullPath(executable))!;
        CheckAncestors(directory);
        var marker = Path.Combine(directory, "nebula-installation.ini");
        if (new FileInfo(marker).Length > 16384 || (File.GetAttributes(marker) & FileAttributes.ReparsePoint) != 0)
            throw new InvalidDataException("安装标记无效，请保留数据并检查安装目录。");
        var fields = ParseMarker(File.ReadAllLines(marker));
        return new(directory, Path.Combine(directory, "NebulaLauncher.App.exe"), Path.Combine(directory, fields["Uninstaller"]));
    }

    internal static IReadOnlyDictionary<string, string> ParseMarker(IEnumerable<string> lines)
    {
        var fields = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase); var inSection = false;
        foreach (var raw in lines)
        {
            var line = raw.Trim();
            if (line.Length == 0 || line.StartsWith(';')) continue;
            if (line.StartsWith('[')) { inSection = line.Equals("[NebulaLauncher]", StringComparison.OrdinalIgnoreCase); continue; }
            if (!inSection) continue;
            var split = line.IndexOf('=');
            if (split < 1 || !fields.TryAdd(line[..split].Trim(), line[(split + 1)..].Trim()))
                throw new InvalidDataException("安装标记含无效或重复项目。");
        }
        if (!fields.TryGetValue("SchemaVersion", out var schema) || schema != "1" ||
            !fields.TryGetValue("ProductId", out var product) || !product.Equals(ProductId, StringComparison.OrdinalIgnoreCase) ||
            !fields.TryGetValue("Uninstaller", out var uninstaller) ||
            !Regex.IsMatch(uninstaller, @"\Aunins[0-9]{3}\.exe\z", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant))
            throw new InvalidDataException("无法确认星云启动器安装或卸载文件。");
        return fields;
    }

    internal static void CheckAncestors(string path)
    {
        for (var current = new DirectoryInfo(Path.GetFullPath(path)); current is not null; current = current.Parent)
            if (current.Exists && (current.Attributes & FileAttributes.ReparsePoint) != 0)
                throw new InvalidDataException("维护路径含目录链接，操作已停止。");
    }
}

using System.Text.RegularExpressions;

namespace NebulaLauncher.Application.Catalog;

public sealed record ShortcutMetadata(string TargetPath = "", string Arguments = "", string IconPath = "",
    int IconIndex = 0, bool IsDirectory = false, string WorkingDirectory = "");

// Conservative, explainable rules. Unknown links remain available; manual imports bypass this policy.
public static class ShortcutInclusionPolicy
{
    private static readonly Regex AuxiliaryName = new(
        @"(?:^|[\s_.()\-])(uninstall(?:er)?|unins\d*|read[ _-]?me|documentation|manual|help|changelog|release[ _-]?notes|license|faq)(?:$|[\s_.()\-])|卸载|解除安装|使用说明|用户手册|帮助文档|更新日志|许可协议|检查更新|check for updates",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex UninstallArgument = new(@"(?:^|\s)[/-]{1,2}(?:uninstall|remove)(?:\s|$|=)",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly HashSet<string> DocumentExtensions = new(StringComparer.OrdinalIgnoreCase)
        { ".txt", ".pdf", ".chm", ".hlp", ".htm", ".html", ".md", ".rtf", ".doc", ".docx", ".odt" };

    public static string? ExclusionReason(string name, ShortcutMetadata metadata)
    {
        var target = metadata.TargetPath.Trim().Trim('"');
        var filename = target.Replace('\\', '/').Split('/').Last();
        if (AuxiliaryName.IsMatch(name) || AuxiliaryName.IsMatch(filename)) return "卸载、帮助或其他辅助入口";
        if (Regex.IsMatch(filename, @"^(?:uninstall(?:er)?(?:32|64)?|unins\d*|unwise(?:32|64)?)\.exe$", RegexOptions.IgnoreCase))
            return "卸载程序";
        if (UninstallArgument.IsMatch(metadata.Arguments) ||
            filename.Equals("msiexec.exe", StringComparison.OrdinalIgnoreCase) &&
            Regex.IsMatch(metadata.Arguments, @"(?:^|\s)[/-](?:x(?=\s|\{|\""|$)|uninstall\b)", RegexOptions.IgnoreCase))
            return "卸载命令";
        if (metadata.IsDirectory) return "文件夹入口";
        if (Uri.TryCreate(target, UriKind.Absolute, out var uri))
        {
            if (uri.Scheme is "http" or "https") return "网页入口";
            if (uri.IsFile) target = uri.LocalPath;
        }
        if (DocumentExtensions.Contains(Path.GetExtension(target))) return "文档快捷方式";
        if (filename.Equals("hh.exe", StringComparison.OrdinalIgnoreCase)) return "帮助文档查看器入口";
        if (filename.Equals("notepad.exe", StringComparison.OrdinalIgnoreCase) &&
            Regex.IsMatch(metadata.Arguments, @"\.(txt|md|log)(?:\""|\s|$)", RegexOptions.IgnoreCase)) return "文档打开命令";
        return null;
    }
}

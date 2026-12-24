namespace NebulaLauncher.Application.Catalog;

// Deterministic local hints, not Windows' private Start-menu database or an online model.
public static class ApplicationCategoryClassifier
{
    private static readonly HashSet<string> BrowserHosts = new(StringComparer.OrdinalIgnoreCase) { "chrome", "msedge", "firefox" };
    private static readonly HashSet<string> ShellHosts = new(StringComparer.OrdinalIgnoreCase)
        { "cmd", "powershell", "pwsh", "explorer", "rundll32", "mmc", "wscript", "cscript" };
    private static readonly (string Category, string[] Executables, string[] Names)[] Rules =
    [
        (FunctionalCategories.Office,
            ["winword", "excel", "powerpnt", "outlook", "onenote", "msaccess", "mspub", "visio", "winproj", "wps", "wpp", "et", "soffice", "acrobat", "acrord32", "foxitpdfreader", "notion", "obsidian", "wordpad", "mailmaster"],
            ["microsoft word", "microsoft excel", "microsoft powerpoint", "microsoft office", "word", "excel", "powerpoint", "onenote", "outlook", "publisher", "wps", "libreoffice", "office", "notion", "obsidian", "adobe acrobat", "办公", "学习", "有道词典", "网易邮箱大师"]),
        (FunctionalCategories.Creative,
            ["photoshop", "illustrator", "indesign", "afterfx", "adobe premiere pro", "blender", "krita", "gimp", "inkscape", "figma", "resolve", "unity", "unrealeditor", "acad", "fusion360", "sldworks", "freecad", "kicad", "easyeda-pro"],
            ["adobe photoshop", "photoshop", "adobe illustrator", "illustrator", "adobe premiere", "adobe after effects", "blender", "krita", "gimp", "inkscape", "figma", "davinci resolve", "unity", "unreal engine", "autocad", "autodesk", "solidworks", "freecad", "kicad", "easyeda", "misumi frames", "创作", "设计", "剪映", "嘉立创EDA", "嘉立创下单助手"]),
        (FunctionalCategories.Development,
            ["code", "devenv", "rider64", "idea64", "pycharm64", "webstorm64", "clion64", "datagrip64", "notepad++", "sublime_text", "git-bash", "git-gui", "docker desktop", "postman", "dbeaver", "heidisql", "ssms", "python", "pythonw", "arduino", "arduino ide", "uv4", "uv5", "st-link_cli", "stm32_st-link_utility", "wechatdevtools", "vmware", "wpa", "wprui", "gpuview", "appverif"],
            ["visual studio", "microsoft visual studio", "jetbrains", "intellij", "pycharm", "webstorm", "rider", "clion", "datagrip", "notepad++", "sublime text", "git", "docker", "postman", "dbeaver", "python", "node.js", "arduino", "keil", "st-link", "stm32", "vmware", "application verifier", "windows app cert kit", "windows software development kit", "windows performance", "gpuview", "tools for desktop apps", "tools for uwp apps", "sample desktop apps", "sample uwp apps", "developer command prompt", "developer powershell", "x64 native tools", "x86 native tools", "x64_x86 cross tools", "x86_x64 cross tools", "debuggable package manager", "virtual network editor", "cc switch", "开发", "编程", "微信开发者工具"]),
        (FunctionalCategories.Media,
            ["vlc", "mpv", "potplayer", "potplayer64", "wmplayer", "spotify", "qqmusic", "cloudmusic", "foobar2000", "audacity", "obs64"],
            ["vlc", "potplayer", "spotify", "foobar2000", "audacity", "obs studio", "bilibili-video-downloader", "影音", "音乐", "网易云音乐", "qq音乐", "哔哩哔哩"]),
        (FunctionalCategories.Games,
            ["steam", "steamvr", "epicgameslauncher", "battle.net", "galaxyclient", "ubisoftconnect", "upc", "eadesktop", "origin", "minecraftlauncher", "robloxplayerbeta", "wegame", "riotclientservices", "mycard"],
            ["steam", "steamvr", "epic games", "battle.net", "gog galaxy", "ubisoft connect", "ea app", "minecraft", "roblox", "wegame", "riot client", "hoyoplay", "mycard", "游戏", "原神", "崩坏", "绝区零", "战网", "英雄联盟", "米哈游启动器", "雷神加速器"]),
        (FunctionalCategories.Internet,
            ["chrome", "msedge", "firefox", "opera", "vivaldi", "brave", "iexplore", "wechat", "weixin", "qq", "tim", "telegram", "discord", "slack", "teams", "ms-teams", "zoom", "lync", "onedrive", "baidunetdisk", "idman", "todesk", "clash-verge"],
            ["google chrome", "microsoft edge", "mozilla firefox", "firefox", "opera", "vivaldi", "brave", "wechat", "weixin", "qq", "telegram", "discord", "slack", "microsoft teams", "zoom", "skype for business", "onedrive", "internet download manager", "todesk", "clash verge", "网络", "通讯", "浏览器", "微信", "腾讯会议", "百度网盘"]),
        (FunctionalCategories.System,
            ["explorer", "cmd", "powershell", "pwsh", "wt", "taskmgr", "regedit", "control", "mmc", "snippingtool", "7zfm", "winrar", "peazip", "everything", "rufus", "calc", "dfrgui", "cleanmgr", "msconfig", "msinfo32", "resmon", "perfmon", "mstsc", "narrator", "magnify", "osk", "recoverydrive", "mdsched", "iscsicpl", "psr", "pixpin", "quicklook"],
            ["windows powershell", "powershell", "terminal", "windows terminal", "7-zip", "360 zip", "winrar", "peazip", "everything", "rufus", "system tools", "windows tools", "administrative tools", "component services", "computer management", "disk cleanup", "event viewer", "file explorer", "iscsi initiator", "livecaptions", "logitech g hub", "magnify", "memory diagnostics", "narrator", "nvidia app", "odbc data sources", "on-screen keyboard", "performance monitor", "print management", "recoverydrive", "remote desktop", "resource monitor", "security configuration", "services", "steps recorder", "system configuration", "system information", "task scheduler", "voiceaccess", "windows defender firewall", "pixpin", "quicklook", "系统工具", "系统设置", "文件管理", "命令提示符", "任务管理器", "注册表编辑器", "计算器"])
    ];

    public static string Classify(string name, ShortcutMetadata metadata, string relativeShortcutPath = "")
    {
        var target = metadata.TargetPath.Trim().Trim('"').Replace('\\', '/');
        if (Uri.TryCreate(target, UriKind.Absolute, out var uri) &&
            uri.Scheme is "steam" or "com.epicgames.launcher" or "uplay" or "battlenet" or "origin")
            return FunctionalCategories.Games;

        var filename = target.Split('/').Last();
        var executable = filename.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? filename[..^4] : filename;
        // Browser-hosted apps can carry a more specific product name (for example Word or Notion).
        if (BrowserHosts.Contains(executable) &&
            metadata.Arguments.Contains("--app", StringComparison.OrdinalIgnoreCase))
        {
            var webApp = MatchName(name);
            if (webApp is not null) return webApp;
        }
        // Generic Shell hosts also launch development consoles and special Windows tools.
        if (ShellHosts.Contains(executable))
        {
            var hosted = MatchName(name) ?? MatchFolders(relativeShortcutPath);
            if (hosted is not null) return hosted;
        }
        foreach (var rule in Rules)
            if (rule.Executables.Contains(executable, StringComparer.OrdinalIgnoreCase)) return rule.Category;

        var named = MatchName(name);
        if (named is not null) return named;
        // A specific executable match wins over installation-directory hints: Blender may be installed by Steam.
        if (target.Contains("/steamapps/common/", StringComparison.OrdinalIgnoreCase) ||
            target.Contains("/epic games/", StringComparison.OrdinalIgnoreCase)) return FunctionalCategories.Games;

        // Only source-relative folders count, so a username or drive root such as 'Games' cannot classify everything.
        return MatchFolders(relativeShortcutPath) ?? FunctionalCategories.Other;
    }

    private static string? MatchFolders(string relativeShortcutPath)
    {
        var folders = relativeShortcutPath.Replace('\\', '/').Split('/').SkipLast(1).Reverse();
        foreach (var folder in folders)
        {
            var category = MatchName(folder);
            if (category is not null) return category;
            if (folder.Equals("Games", StringComparison.OrdinalIgnoreCase)) return FunctionalCategories.Games;
        }
        return null;
    }

    private static string? MatchName(string value)
    {
        value = value.Trim();
        foreach (var rule in Rules)
            foreach (var name in rule.Names)
                if (value.StartsWith(name, StringComparison.OrdinalIgnoreCase) &&
                    (value.Length == name.Length || name.Any(c => c > 127) || !char.IsLetter(value[name.Length])))
                    return rule.Category;
        return null;
    }
}

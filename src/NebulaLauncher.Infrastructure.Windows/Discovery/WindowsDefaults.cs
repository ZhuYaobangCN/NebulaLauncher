using NebulaLauncher.Core.Models;
using NebulaLauncher.Application.Catalog;

namespace NebulaLauncher.Infrastructure.Windows.Discovery;

public static class WindowsDefaults
{
    public static LauncherSettings CreateSettings() => new()
    {
        ScreenFlipEnabled = false,
        ScreenLockEnabled = false,
        Components = LauncherComponentSettings.LightweightDefaults,
        Sources = new[]
        {
            new ApplicationSource("start-menu-user", "个人开始菜单", Environment.GetFolderPath(Environment.SpecialFolder.Programs), "installed"),
            new ApplicationSource("start-menu-common", "公共开始菜单", Environment.GetFolderPath(Environment.SpecialFolder.CommonPrograms), "installed")
        }.Where(x => !string.IsNullOrEmpty(x.DirectoryPath)).ToArray()
    };

    public static CatalogSnapshot CreateCatalog() => new(
    [.. FunctionalCategories.All, new("manual", "我的快捷方式", "#B7A7ED")],
    [
        new("system:explorer", "文件管理", "system", "system", new(LaunchTargetKind.Executable, Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe"))),
        new("system:settings", "系统设置", "system", "system", new(LaunchTargetKind.Uri, "ms-settings:")),
        new("system:calculator", "计算器", "system", "system", new(LaunchTargetKind.Executable, Path.Combine(Environment.SystemDirectory, "calc.exe")))
    ]);
}

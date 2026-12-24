using NebulaLauncher.Core.Models;

namespace NebulaLauncher.Application.Catalog;

public static class DemoCatalog
{
    public static CatalogSnapshot Create()
    {
        Category[] categories =
        [
            new("create", "创作设计", "#B7A7ED"),
            new("build", "开发工具", "#87CBB7"),
            new("focus", "日常效率", "#E2BC88"),
            new("system", "系统工具", "#8BAFE0")
        ];
        string[][] names =
        [
            ["图像编辑", "矢量设计", "三维创作", "视频剪辑", "灵感收藏", "配色工具", "字体管理", "素材库"],
            ["代码编辑器", "终端", "版本管理", "接口调试", "数据库", "开发文档", "容器工具", "性能分析", "项目管理", "日志查看"],
            ["笔记", "日历", "待办事项", "文档", "表格", "浏览器"],
            ["文件管理", "系统设置", "计算器", "任务管理", "截图", "磁盘工具"]
        ];
        var items = categories.SelectMany((category, index) => names[index].Select((name, i) =>
            new LauncherItem($"demo:{category.Id}:{i}", name, category.Id, "demo",
                new(LaunchTargetKind.Shortcut, ""), IsDemo: true))).ToArray();
        return new(categories, items);
    }
}

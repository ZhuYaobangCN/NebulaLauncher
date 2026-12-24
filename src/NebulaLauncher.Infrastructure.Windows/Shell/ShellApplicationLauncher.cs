using System.Diagnostics;
using NebulaLauncher.Application.Contracts;
using NebulaLauncher.Application.Catalog;
using NebulaLauncher.Core.Models;

namespace NebulaLauncher.Infrastructure.Windows.Shell;

public sealed class ShellApplicationLauncher : IApplicationLauncher
{
    public void Launch(LauncherItem item)
    {
        if (item.IsDemo) throw new InvalidOperationException("这是布局演示项目，请在正式模式中导入应用。");
        var target = item.Target;
        if (RegisteredApplicationIdentity.TryGetAppId(target, out _))
        {
            new WindowsRegisteredApplications().Launch(target);
            return;
        }
        if (target.Kind is LaunchTargetKind.Shortcut or LaunchTargetKind.Executable && !File.Exists(target.Value))
            throw new FileNotFoundException("启动文件已移动或不存在，请刷新来源或重新导入。", target.Value);
        var startInfo = new ProcessStartInfo(target.Value) { UseShellExecute = true };
        if (target.RunAsAdministrator) startInfo.Verb = "runas";
        if (!string.IsNullOrWhiteSpace(target.Arguments)) startInfo.Arguments = target.Arguments;
        if (!string.IsNullOrWhiteSpace(target.WorkingDirectory)) startInfo.WorkingDirectory = target.WorkingDirectory;
        // ShellExecute receives the .lnk itself so its arguments and working directory are preserved.
        Process.Start(startInfo)?.Dispose();
    }
}

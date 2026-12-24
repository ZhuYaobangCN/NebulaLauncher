using NebulaLauncher.Core.Models;

namespace NebulaLauncher.Application.Widgets;

public sealed record WidgetDisplay(string Value, string Caption, double Progress, bool IsComplete);

public interface IWidgetScriptEngine
{
    WidgetDisplay Render(DesktopWidget widget, DateTimeOffset now, DateOnly today);
    DesktopWidget Apply(DesktopWidget widget, string action, DateTimeOffset now);
}

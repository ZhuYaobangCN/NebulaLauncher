using NebulaLauncher.Application.Contracts;
using NebulaLauncher.Core.Models;

namespace NebulaLauncher.Application.Display;

public sealed record ScreenFlipResult(bool Success, string Message);

// Independent of launcher visibility, catalog, layout, and persistence.
public sealed class ScreenFlipService(IDisplayOrientationController controller)
{
    private DisplayOrientation? _original;
    public bool HasPendingRestore => _original is not null;

    public ScreenFlipResult Toggle()
    {
        if (HasPendingRestore) return Restore();
        try
        {
            var original = controller.GetAtPointer();
            if (original.QuarterTurns > 3) throw new InvalidOperationException("屏幕方向无效。");
            controller.Apply(original, (original.QuarterTurns + 2) % 4);
            _original = original;
            return new(true, "屏幕已翻转 180°；再次按 Ctrl + Alt + ↑ 恢复这块屏幕。");
        }
        catch (Exception exception) { return new(false, $"无法翻转屏幕：{exception.Message}"); }
    }

    public ScreenFlipResult Restore()
    {
        if (_original is not { } original) return new(true, "没有需要恢复的屏幕。");
        try
        {
            var current = controller.Read(original.DeviceName);
            if (current.DeviceIdentity != original.DeviceIdentity)
            {
                _original = null;
                return new(false, "原屏幕连接已被替换，未更改其他屏幕。请重新选择要翻转的屏幕。");
            }
            if (current.QuarterTurns != original.QuarterTurns && current.QuarterTurns != (original.QuarterTurns + 2) % 4)
            {
                _original = null;
                return new(false, "屏幕方向已由其他操作改变，已保留当前方向。");
            }
            if (current.QuarterTurns != original.QuarterTurns) controller.Apply(current, original.QuarterTurns);
            _original = null;
            return new(true, "屏幕已恢复到翻转前的方向。");
        }
        catch (Exception exception)
        {
            // Keep the original identity after unplugging or a failed restore so the next press can retry.
            return new(false, $"暂时无法恢复屏幕：{exception.Message} 可再次按快捷键重试。");
        }
    }
}

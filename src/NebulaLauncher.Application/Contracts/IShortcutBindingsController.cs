using NebulaLauncher.Core.Models;

namespace NebulaLauncher.Application.Contracts;

public sealed record ShortcutApplyResult(bool Success, string? Error = null, bool RollbackSucceeded = true);

public interface IShortcutBindingsController
{
    ShortcutApplyResult TryApply(ShortcutConfiguration configuration);
}

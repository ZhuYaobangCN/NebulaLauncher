using NebulaLauncher.Core.Models;

namespace NebulaLauncher.Application.Contracts;

public sealed class SourceChangeEventArgs(long generation, bool requiresFullRescan) : EventArgs
{
    public long Generation { get; } = generation;
    public bool RequiresFullRescan { get; } = requiresFullRescan;
}

public interface IApplicationSourceMonitor : IDisposable
{
    long Generation { get; }
    event EventHandler<SourceChangeEventArgs>? Changed;
    IReadOnlyList<string> Configure(IReadOnlyList<ApplicationSource> sources, bool enabled);
}

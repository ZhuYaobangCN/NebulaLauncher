using NebulaLauncher.Core.Models;

namespace NebulaLauncher.Application.Contracts;

public interface ISystemSessionMonitor : IDisposable
{
    SystemSessionState State { get; }
    event Action<SystemSessionState>? Changed;
}

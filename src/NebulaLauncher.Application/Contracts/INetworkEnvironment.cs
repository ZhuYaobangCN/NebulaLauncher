using NebulaLauncher.Core.Models;

namespace NebulaLauncher.Application.Contracts;

public interface INetworkEnvironment
{
    Task<NetworkEnvironmentState> ReadAsync(MihomoConnectionSettings settings, CancellationToken cancellationToken = default);
    Task SelectAsync(MihomoConnectionSettings settings, string group, string selection, CancellationToken cancellationToken = default);
}

public interface ISecretProtector
{
    string Protect(string value);
    string Unprotect(string value);
}

public sealed class UnavailableNetworkEnvironment : INetworkEnvironment
{
    public Task<NetworkEnvironmentState> ReadAsync(MihomoConnectionSettings settings, CancellationToken cancellationToken = default) =>
        Task.FromResult(new NetworkEnvironmentState(null, null, null, [], "代理控制尚未连接；演示模式不会访问真实代理。"));
    public Task SelectAsync(MihomoConnectionSettings settings, string group, string selection, CancellationToken cancellationToken = default) =>
        Task.FromException(new InvalidOperationException("代理控制尚未连接。"));
}

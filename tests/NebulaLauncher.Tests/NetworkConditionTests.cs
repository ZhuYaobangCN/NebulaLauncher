using System.Net;
using System.Net.Http;
using System.Text.Json;
using NebulaLauncher.Application.Contracts;
using NebulaLauncher.Application.Network;
using NebulaLauncher.Core.Models;
using NebulaLauncher.Infrastructure.Windows.Network;

namespace NebulaLauncher.Tests;

public sealed class NetworkConditionTests
{
    [Theory]
    [InlineData(false, false, NetworkCheckStatus.Satisfied)]
    [InlineData(true, false, NetworkCheckStatus.Mismatch)]
    [InlineData(false, true, NetworkCheckStatus.Mismatch)]
    [InlineData(null, false, NetworkCheckStatus.Unknown)]
    [InlineData(false, null, NetworkCheckStatus.Unknown)]
    public void ProxyOffRequiresBothCaptureStatesKnownAndDisabled(bool? system, bool? tun, NetworkCheckStatus expected)
    {
        var check = NetworkLaunchPolicy.Check(new(NetworkConditionKind.ProxyOff), new(system, tun, "direct", []));
        Assert.Equal(expected, check.Status);
    }

    [Fact]
    public void SelectedProxyRequiresCaptureModeAndExactLiveMembership()
    {
        var rule = new AppNetworkRule(NetworkConditionKind.SelectedProxy, "工作", "节点 B");
        var state = new NetworkEnvironmentState(true, false, "rule", [new("工作", "Selector", "节点 A", ["节点 A", "节点 B"])]);
        var mismatch = NetworkLaunchPolicy.Check(rule, state);
        Assert.True(mismatch.CanSwitch); Assert.Equal(NetworkCheckStatus.Mismatch, mismatch.Status);
        Assert.Equal(NetworkCheckStatus.Satisfied, NetworkLaunchPolicy.Check(rule, state with
            { Groups = [state.Groups[0] with { Selected = "节点 B" }] }).Status);
        Assert.Equal(NetworkCheckStatus.Mismatch, NetworkLaunchPolicy.Check(rule, state with { Mode = "direct" }).Status);
        Assert.False(NetworkLaunchPolicy.Check(rule, state with { Mode = "global" }).CanSwitch);
        Assert.Equal(NetworkCheckStatus.Mismatch, NetworkLaunchPolicy.Check(rule, state with { SystemProxyEnabled = false }).Status);
        Assert.False(NetworkLaunchPolicy.Check(rule, state with { Groups = [] }).CanSwitch);
        Assert.False(NetworkLaunchPolicy.Check(rule, state with { Groups = [state.Groups[0] with { Members = ["节点 A"] }] }).CanSwitch);
        Assert.False(NetworkLaunchPolicy.Check(rule, state with { Groups = [state.Groups[0] with { Type = "URLTest" }] }).CanSwitch);
        Assert.Equal(NetworkCheckStatus.Unknown, NetworkLaunchPolicy.Check(rule, state with { Error = "离线" }).Status);
    }

    [Theory]
    [InlineData("http://example.com:9097")]
    [InlineData("http://127.0.0.1:9097/configs")]
    [InlineData("http://name:secret@localhost:9097")]
    [InlineData("file:///C:/file")]
    public void ControllerOnlyAcceptsLocalHttpOrigin(string endpoint) =>
        Assert.Throws<ArgumentException>(() => new MihomoConnectionSettings { Endpoint = endpoint }.ControllerUri());

    [Fact]
    public async Task HttpApiAuthenticatesParsesAndEncodesSelectionWithoutRunningAnyProxy()
    {
        var handler = new ApiFixture();
        using var environment = new MihomoNetworkEnvironment(new FixtureSecrets(), () => true, handler);
        var connection = new MihomoConnectionSettings { ProtectedSecret = "fixture-token" };
        var state = await environment.ReadAsync(connection);
        Assert.Null(state.Error); Assert.False(state.TunEnabled); Assert.True(state.SystemProxyEnabled);
        Assert.Equal("test-version", state.Version); Assert.Equal("节点 A", Assert.Single(state.Groups).Selected);
        await environment.SelectAsync(connection, "工作 / A", "节点 B", CancellationToken.None);
        var put = handler.Requests.Last();
        Assert.Equal(HttpMethod.Put, put.Method);
        Assert.Contains("%2F", put.Path, StringComparison.OrdinalIgnoreCase);
        Assert.Equal("Bearer fixture-token", put.Authorization);
        using var body = JsonDocument.Parse(put.Body!);
        Assert.Equal("节点 B", body.RootElement.GetProperty("name").GetString());
        Assert.All(handler.Requests, request => Assert.StartsWith("/", request.Path));
    }

    [Theory]
    [InlineData(".")]
    [InlineData("..")]
    [InlineData("")]
    public async Task AmbiguousGroupPathsNeverSendSelectionRequests(string group)
    {
        var handler = new ApiFixture();
        using var environment = new MihomoNetworkEnvironment(new FixtureSecrets(), () => true, handler);
        await Assert.ThrowsAsync<InvalidOperationException>(() => environment.SelectAsync(new(), group, "节点 B"));
        Assert.Empty(handler.Requests);
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized)]
    [InlineData(HttpStatusCode.InternalServerError)]
    [InlineData(HttpStatusCode.Found)]
    public async Task ControllerFailuresRemainUnknownAndDoNotExposeBodyOrSecrets(HttpStatusCode code)
    {
        var handler = new ApiFixture { Status = code };
        using var environment = new MihomoNetworkEnvironment(new FixtureSecrets(), () => false, handler);
        var state = await environment.ReadAsync(new() { ProtectedSecret = "private-fixture" });
        Assert.NotNull(state.Error); Assert.Null(state.TunEnabled);
        Assert.DoesNotContain("private-fixture", state.Error); Assert.DoesNotContain("sensitive-response", state.Error);
        Assert.Equal(NetworkCheckStatus.Unknown, NetworkLaunchPolicy.Check(new(NetworkConditionKind.ProxyOff), state).Status);
    }

    [Fact]
    public async Task MissingTunFieldAndInvalidJsonCannotBeAssumedOff()
    {
        var handler = new ApiFixture { Config = "{\"mode\":\"rule\"}" };
        using var environment = new MihomoNetworkEnvironment(new FixtureSecrets(), () => false, handler);
        var state = await environment.ReadAsync(new());
        Assert.Null(state.TunEnabled);
        Assert.Equal(NetworkCheckStatus.Unknown, NetworkLaunchPolicy.Check(new(NetworkConditionKind.ProxyOff), state).Status);
        handler.Config = "broken json";
        Assert.NotNull((await environment.ReadAsync(new())).Error);
    }

    [Fact]
    public async Task CancellationReachesHttpAndNeverReportsSatisfied()
    {
        using var environment = new MihomoNetworkEnvironment(new FixtureSecrets(), () => false, new WaitingHandler());
        using var cancellation = new CancellationTokenSource();
        var read = environment.ReadAsync(new(), cancellation.Token);
        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => read);
    }

    [Fact]
    public void WindowsSecretProtectionRoundTripsAndDoesNotStorePlaintext()
    {
        var protector = new WindowsSecretProtector();
        var protectedValue = protector.Protect("fixture-control-key");
        Assert.DoesNotContain("fixture-control-key", protectedValue);
        Assert.Equal("fixture-control-key", protector.Unprotect(protectedValue));
        Assert.Equal("", protector.Unprotect(protector.Protect("")));
    }

    private sealed class FixtureSecrets : ISecretProtector
    {
        public string Protect(string value) => value;
        public string Unprotect(string value) => value;
    }
    private sealed class ApiFixture : HttpMessageHandler
    {
        public HttpStatusCode Status { get; set; } = HttpStatusCode.OK;
        public string Config { get; set; } = "{\"mode\":\"rule\",\"tun\":{\"enable\":false}}";
        public List<(HttpMethod Method, string Path, string? Authorization, string? Body)> Requests { get; } = [];
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Add((request.Method, request.RequestUri!.AbsolutePath, request.Headers.Authorization?.ToString(),
                request.Content is null ? null : await request.Content.ReadAsStringAsync(cancellationToken)));
            var body = Status != HttpStatusCode.OK ? "sensitive-response" : request.RequestUri.AbsolutePath switch
            {
                "/version" => "{\"version\":\"test-version\"}",
                "/configs" => Config,
                "/proxies" => "{\"proxies\":{\"工作 / A\":{\"type\":\"Selector\",\"now\":\"节点 A\",\"all\":[\"节点 A\",\"节点 B\"]}}}",
                _ => "{}"
            };
            return new(Status) { Content = new StringContent(body) };
        }
    }
    private sealed class WaitingHandler : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        { await Task.Delay(Timeout.Infinite, cancellationToken); return new(HttpStatusCode.OK); }
    }
}

using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using NebulaLauncher.Application.Contracts;
using NebulaLauncher.Application.Widgets;
using NebulaLauncher.Core.Models;
using NebulaLauncher.Infrastructure.Windows.Widgets;

namespace NebulaLauncher.Tests;

public sealed class AiUsageSourceTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 24, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task ReadsBothProvidersWithProtectedKeyAndDocumentedCliArguments()
    {
        var secrets = new StubSecrets();
        var requests = new List<HttpRequestMessage>();
        var handler = new StubHandler(request =>
        {
            requests.Add(request);
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("""{"is_available":true,"balance_infos":[{"currency":"CNY","total_balance":"88.80","granted_balance":"8.80","topped_up_balance":"80.00"}]}""", Encoding.UTF8, "application/json")
            };
        });
        string? capturedExe = null;
        string[]? capturedArgs = null;
        using var source = new WindowsAiUsageSource(secrets, handler,
            (exe, args, _) =>
            {
                capturedExe = exe; capturedArgs = args;
                return Task.FromResult(new CliCommandResult(0, """{"command_result":{"status":"success","data":{"plan":"Google AI Pro","credits":{"balance":30},"groups":[{"id":"gemini","buckets":[{"id":"5-hour-limit","remaining_fraction":0.75,"reset_time":"2026-12-24T16:00:00Z"}]}]}}}""", ""));
            },
            _ => @"C:\Fixture\agy.exe",
            new FixedClock(Now));

        var settings = new AiUsageWidgetSettings
        {
            GeminiEnabled = true,
            DeepSeekEnabled = true,
            ProtectedDeepSeekApiKey = secrets.Protect("sk-secret-value-12345")
        };
        var snapshot = await source.ReadAsync(settings);

        Assert.Equal(Now, snapshot.UpdatedUtc);
        Assert.Equal(AiProviderState.Available, snapshot.Gemini.State);
        Assert.Equal(0.75, snapshot.Gemini.ShortWindowRemainingFraction);
        Assert.Equal(@"C:\Fixture\agy.exe", capturedExe);
        Assert.NotNull(capturedArgs);
        Assert.Equal(["usage", "--json"], capturedArgs);

        Assert.Single(requests);
        Assert.Equal(WindowsAiUsageSource.DefaultDeepSeekBalanceUri, requests[0].RequestUri);
        Assert.Equal("Bearer", requests[0].Headers.Authorization?.Scheme);
        Assert.Equal("sk-secret-value-12345", requests[0].Headers.Authorization?.Parameter);
        Assert.Equal(AiProviderState.Available, snapshot.DeepSeek.State);
        Assert.Equal(88.80m, snapshot.DeepSeek.TotalBalance);
        Assert.Equal("CNY", snapshot.DeepSeek.Currency);
    }

    [Fact]
    public async Task DisabledAndUnconfiguredProvidersSkipNetworkAndProcessCalls()
    {
        var httpCalls = 0; var cliCalls = 0;
        using var source = new WindowsAiUsageSource(new StubSecrets(),
            new StubHandler(_ => { httpCalls++; return new(HttpStatusCode.OK); }),
            (_, _, _) => { cliCalls++; return Task.FromResult(new CliCommandResult(0, "{}", "")); },
            _ => @"C:\Fixture\agy.exe",
            new FixedClock(Now));

        var snapshot = await source.ReadAsync(new AiUsageWidgetSettings { GeminiEnabled = false, DeepSeekEnabled = true, ProtectedDeepSeekApiKey = "" });
        Assert.Equal(0, httpCalls);
        Assert.Equal(0, cliCalls);
        Assert.Equal(AiProviderState.Disabled, snapshot.Gemini.State);
        Assert.Equal(AiProviderState.Unconfigured, snapshot.DeepSeek.State);
    }

    [Fact]
    public async Task ProviderErrorsStayIsolatedAndNeverLeakSecretValues()
    {
        var secrets = new StubSecrets();
        var protectedKey = secrets.Protect("sk-never-leak-this-key");
        using var source = new WindowsAiUsageSource(secrets,
            new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.Unauthorized) { Content = new StringContent("invalid sk-never-leak-this-key") }),
            (_, _, _) => Task.FromResult(new CliCommandResult(0, """{"plan":"Google AI Pro","groups":[{"id":"gemini","buckets":[{"id":"weekly","remaining_fraction":0.9}]}]}""", "")),
            _ => @"C:\Fixture\agy.exe",
            new FixedClock(Now));

        var snapshot = await source.ReadAsync(new AiUsageWidgetSettings { ProtectedDeepSeekApiKey = protectedKey });
        Assert.Equal(AiProviderState.Available, snapshot.Gemini.State);
        Assert.Equal(0.9, snapshot.Gemini.WeeklyRemainingFraction);
        Assert.Equal(AiProviderState.Error, snapshot.DeepSeek.State);
        Assert.Contains("密钥无效", snapshot.DeepSeek.Error);
        Assert.DoesNotContain("sk-never-leak-this-key", snapshot.DeepSeek.Error);
    }

    [Fact]
    public async Task HandlesDecryptFailureMissingCliAuthErrorAndHttpErrors()
    {
        using var decryptFail = new WindowsAiUsageSource(new FailingSecrets(),
            new StubHandler(_ => throw new InvalidOperationException("HTTP must not run when decryption fails.")),
            (_, _, _) => Task.FromResult(new CliCommandResult(1, "", "Please login first")),
            _ => null,
            new FixedClock(Now));
        var first = await decryptFail.ReadAsync(new AiUsageWidgetSettings { ProtectedDeepSeekApiKey = "corrupt-cipher" });
        Assert.Equal(AiProviderState.Error, first.Gemini.State);
        Assert.Contains("未找到 agy", first.Gemini.Error);
        Assert.Equal(AiProviderState.Error, first.DeepSeek.State);
        Assert.Contains("无法解密", first.DeepSeek.Error);
        Assert.DoesNotContain("corrupt-cipher", first.DeepSeek.Error);

        var secrets = new StubSecrets();
        using var cliAuthFail = new WindowsAiUsageSource(secrets,
            new StubHandler(_ => new HttpResponseMessage((HttpStatusCode)429)),
            (_, _, _) => Task.FromResult(new CliCommandResult(1, "", "Unauthenticated: please sign in")),
            _ => @"C:\Fixture\agy.exe",
            new FixedClock(Now));
        var second = await cliAuthFail.ReadAsync(new AiUsageWidgetSettings { ProtectedDeepSeekApiKey = secrets.Protect("sk-test") });
        Assert.Equal(AiProviderState.Error, second.Gemini.State);
        Assert.Contains("未登录", second.Gemini.Error);
        Assert.Equal(AiProviderState.Error, second.DeepSeek.State);
        Assert.Contains("过于频繁", second.DeepSeek.Error);
    }

    [Fact]
    public async Task RejectsNonHttpsEndpointAndSupportsDemoPlaceholder()
    {
        Assert.Throws<ArgumentException>(() => new WindowsAiUsageSource(new StubSecrets(),
            deepSeekBalanceUri: new Uri("http://api.deepseek.com/user/balance")));

        using var demo = new UnavailableAiUsageSource();
        var snapshot = await demo.ReadAsync(new AiUsageWidgetSettings { GeminiEnabled = true, DeepSeekEnabled = false });
        Assert.Equal(AiProviderState.Error, snapshot.Gemini.State);
        Assert.Contains("演示模式", snapshot.Gemini.Error);
        Assert.Equal(AiProviderState.Disabled, snapshot.DeepSeek.State);
    }

    private sealed class StubSecrets : ISecretProtector
    {
        public string Protect(string value) => "enc:" + Convert.ToBase64String(Encoding.UTF8.GetBytes(value));
        public string Unprotect(string value) => value.StartsWith("enc:", StringComparison.Ordinal)
            ? Encoding.UTF8.GetString(Convert.FromBase64String(value[4..])) : throw new CryptographicException("bad");
    }

    private sealed class FailingSecrets : ISecretProtector
    {
        public string Protect(string value) => throw new CryptographicException("fail");
        public string Unprotect(string value) => throw new CryptographicException("fail");
    }

    private sealed class StubHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(respond(request));
    }

    private sealed class FixedClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }
}

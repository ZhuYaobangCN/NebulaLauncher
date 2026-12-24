using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using NebulaLauncher.Application.Contracts;
using NebulaLauncher.Core.Models;

namespace NebulaLauncher.Infrastructure.Windows.Network;

public sealed class MihomoNetworkEnvironment : INetworkEnvironment, IDisposable
{
    private readonly HttpClient _client;
    private readonly Func<bool?> _systemProxy;
    private readonly ISecretProtector _secrets;
    public MihomoNetworkEnvironment(ISecretProtector secrets, Func<bool?>? systemProxy = null, HttpMessageHandler? handler = null)
    {
        _secrets = secrets;
        _systemProxy = systemProxy ?? new WindowsSystemProxyReader().ReadEnabled;
        _client = new HttpClient(handler ?? new HttpClientHandler { UseProxy = false, AllowAutoRedirect = false })
            { Timeout = TimeSpan.FromSeconds(4) };
    }

    public async Task<NetworkEnvironmentState> ReadAsync(MihomoConnectionSettings settings, CancellationToken cancellationToken = default)
    {
        bool? system = null;
        try
        {
            system = _systemProxy();
            using var version = await GetJsonAsync(settings, "version", cancellationToken);
            if (version.RootElement.GetProperty("version").GetString() is not { Length: > 0 } text) throw new JsonException();
            using var config = await GetJsonAsync(settings, "configs", cancellationToken);
            using var proxies = await GetJsonAsync(settings, "proxies", cancellationToken);
            var root = config.RootElement;
            bool? tun = root.TryGetProperty("tun", out var t) && t.TryGetProperty("enable", out var enabled) &&
                enabled.ValueKind is JsonValueKind.True or JsonValueKind.False ? enabled.GetBoolean() : null;
            var mode = root.TryGetProperty("mode", out var m) ? m.GetString()?.ToLowerInvariant() : null;
            var groups = new List<ProxyGroupState>();
            foreach (var proxy in proxies.RootElement.GetProperty("proxies").EnumerateObject())
            {
                var data = proxy.Value;
                if (!data.TryGetProperty("all", out var members)) continue;
                groups.Add(new(proxy.Name, data.GetProperty("type").GetString() ?? "",
                    data.TryGetProperty("now", out var now) ? now.GetString() : null,
                    members.EnumerateArray().Select(x => x.GetString() ?? "").ToArray()));
            }
            return new(system, tun, mode, groups, Version: text);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch (Exception exception) when (exception is HttpRequestException or OperationCanceledException or
            JsonException or InvalidOperationException or KeyNotFoundException or ArgumentException or FormatException or System.Security.Cryptography.CryptographicException or IOException)
        {
            return new(system, null, null, [], ErrorMessage(exception));
        }
    }

    public async Task SelectAsync(MihomoConnectionSettings settings, string group, string selection, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(group) || group is "." or "..")
            throw new InvalidOperationException("此代理组名称不支持自动切换，请在 Clash Verge Rev 中手动选择后重新检查。");
        using var request = Request(settings, "proxies/" + Uri.EscapeDataString(group), HttpMethod.Put);
        request.Content = new StringContent(JsonSerializer.Serialize(new { name = selection }), Encoding.UTF8, "application/json");
        try
        {
            using var response = await _client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
            response.EnsureSuccessStatusCode();
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch (Exception exception) when (exception is HttpRequestException or OperationCanceledException)
        { throw new InvalidOperationException(ErrorMessage(exception)); }
    }

    private HttpRequestMessage Request(MihomoConnectionSettings settings, string path, HttpMethod method)
    {
        var request = new HttpRequestMessage(method, new Uri(settings.ControllerUri(), path));
        var secret = _secrets.Unprotect(settings.ProtectedSecret);
        if (secret.Length > 0) request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", secret);
        return request;
    }

    private async Task<JsonDocument> GetJsonAsync(MihomoConnectionSettings settings, string path, CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(4));
        cancellationToken = timeout.Token;
        using var request = Request(settings, path, HttpMethod.Get);
        using var response = await _client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        response.EnsureSuccessStatusCode();
        using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
        using var content = new MemoryStream();
        var buffer = new byte[16384];
        int read;
        while ((read = await stream.ReadAsync(buffer, cancellationToken)) > 0)
        {
            if (content.Length + read > 2 * 1024 * 1024) throw new InvalidDataException("控制接口响应过大。" );
            content.Write(buffer, 0, read);
        }
        return JsonDocument.Parse(content.ToArray());
    }

    private static string ErrorMessage(Exception exception) => exception switch
    {
        HttpRequestException { StatusCode: HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden } => "控制密钥不正确，请在网络与代理设置中更新。",
        OperationCanceledException => "代理控制连接超时，请检查 Clash Verge Rev 和控制端口。",
        HttpRequestException => "无法连接代理控制接口，请检查 Clash Verge Rev、控制地址和端口。",
        System.Security.Cryptography.CryptographicException or FormatException => "代理密钥无法解密，请重新输入并保存。",
        _ => "无法读取代理状态，请检查控制地址、密钥及 Mihomo 版本。"
    };

    public void Dispose() => _client.Dispose();
}

using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using NebulaLauncher.Application.Contracts;
using NebulaLauncher.Application.Widgets;
using NebulaLauncher.Core.Models;

namespace NebulaLauncher.Infrastructure.Windows.Widgets;

public readonly record struct CliCommandResult(int ExitCode, string StandardOutput, string StandardError);

/// <summary>Reads Antigravity CLI Gemini quota and DeepSeek API balance over documented paths.</summary>
public sealed class WindowsAiUsageSource : IAiUsageSource
{
    public static readonly Uri DefaultDeepSeekBalanceUri = new("https://api.deepseek.com/user/balance");
    private const int MaximumResponseBytes = 256 * 1024;
    private static readonly char[] UnsafeBatchPathCharacters = ['&', '|', '<', '>', '^', '%', '!', '"', ';', '\r', '\n'];
    private static readonly TimeSpan DeepSeekTimeout = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan AgyTimeout = TimeSpan.FromSeconds(12);
    private readonly ISecretProtector _secrets;
    private readonly HttpClient _client;
    private readonly Func<string, string[], CancellationToken, Task<CliCommandResult>> _runCommand;
    private readonly Func<string?, string?> _resolveAgyExecutable;
    private readonly TimeProvider _time;
    private readonly Uri _deepSeekBalanceUri;

    public WindowsAiUsageSource(ISecretProtector secrets, HttpMessageHandler? httpHandler = null,
        Func<string, string[], CancellationToken, Task<CliCommandResult>>? commandRunner = null,
        Func<string?, string?>? agyExecutableResolver = null,
        TimeProvider? timeProvider = null,
        Uri? deepSeekBalanceUri = null)
    {
        ArgumentNullException.ThrowIfNull(secrets);
        _secrets = secrets;
        _client = new HttpClient(httpHandler ?? new HttpClientHandler { AllowAutoRedirect = false })
        {
            Timeout = Timeout.InfiniteTimeSpan
        };
        _runCommand = commandRunner ?? RunProcessAsync;
        _resolveAgyExecutable = agyExecutableResolver ?? ResolveAgyExecutable;
        _time = timeProvider ?? TimeProvider.System;
        _deepSeekBalanceUri = deepSeekBalanceUri ?? DefaultDeepSeekBalanceUri;
        if (!string.Equals(_deepSeekBalanceUri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("DeepSeek 余额接口必须使用 HTTPS。");
    }

    public async Task<AiUsageSnapshot> ReadAsync(AiUsageWidgetSettings settings, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(settings);
        settings.Validate();
        var geminiTask = ReadGeminiAsync(settings, cancellationToken);
        var deepSeekTask = ReadDeepSeekAsync(settings, cancellationToken);
        await Task.WhenAll(geminiTask, deepSeekTask);
        return new(geminiTask.Result, deepSeekTask.Result, _time.GetUtcNow());
    }

    private async Task<GeminiQuotaSnapshot> ReadGeminiAsync(AiUsageWidgetSettings settings, CancellationToken cancellationToken)
    {
        if (!settings.GeminiEnabled)
            return new(AiProviderState.Disabled, null, null, null, null, null, null, null);
        try
        {
            var executable = _resolveAgyExecutable(settings.AgyPath);
            if (string.IsNullOrWhiteSpace(executable))
                return GeminiError(string.IsNullOrWhiteSpace(settings.AgyPath)
                    ? "未找到 agy，请安装 Antigravity CLI 或在设置中指定路径"
                    : "指定的 agy 路径不存在或不可执行");
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(AgyTimeout);
            var result = await _runCommand(executable, ["usage", "--json"], timeout.Token);
            if (result.ExitCode != 0)
            {
                var detail = (result.StandardError + " " + result.StandardOutput).ToLowerInvariant();
                if (detail.Contains("login") || detail.Contains("sign in") || detail.Contains("unauthenticated") || detail.Contains("auth"))
                    return GeminiError("agy 未登录，请先在终端登录 Antigravity CLI");
                if (detail.Contains("unknown command") || detail.Contains("unrecognized") || detail.Contains("usage"))
                    return GeminiError("agy 版本不支持 usage --json，请升级到 v1.5.22+");
                return GeminiError($"agy 查询失败（退出码 {result.ExitCode}）");
            }
            return AiUsageJsonParser.ParseAgyUsage(result.StandardOutput);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch (OperationCanceledException) { return GeminiError("agy 配额查询超时"); }
        catch (Exception exception) when (exception is InvalidDataException or JsonException or Win32Exception or IOException or ArgumentException or InvalidOperationException)
        {
            return GeminiError(exception is InvalidDataException or JsonException ? "agy 返回的配额格式无法识别" : "无法执行 agy 命令：" + exception.Message);
        }
    }

    private async Task<DeepSeekBalanceSnapshot> ReadDeepSeekAsync(AiUsageWidgetSettings settings, CancellationToken cancellationToken)
    {
        if (!settings.DeepSeekEnabled)
            return new(AiProviderState.Disabled, null, null, null, null, null, null);
        if (string.IsNullOrWhiteSpace(settings.ProtectedDeepSeekApiKey))
            return DeepSeekBalanceSnapshot.Empty;
        string apiKey;
        try
        {
            apiKey = _secrets.Unprotect(settings.ProtectedDeepSeekApiKey);
        }
        catch (Exception exception) when (exception is CryptographicException or FormatException)
        {
            return DeepSeekError("API 密钥无法解密，请重新输入并保存");
        }
        if (string.IsNullOrWhiteSpace(apiKey))
            return DeepSeekBalanceSnapshot.Empty;

        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(DeepSeekTimeout);
            using var request = new HttpRequestMessage(HttpMethod.Get, _deepSeekBalanceUri);
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);
            request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
            using var response = await _client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
            if (response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
                return DeepSeekError("API 密钥无效或无权限");
            if ((int)response.StatusCode == 429)
                return DeepSeekError("请求过于频繁，稍后重试");
            if (!response.IsSuccessStatusCode)
                return DeepSeekError($"DeepSeek 返回 HTTP {(int)response.StatusCode}");
            var payload = await ReadBoundedUtf8Async(response.Content, timeout.Token);
            return AiUsageJsonParser.ParseDeepSeekBalance(payload);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch (OperationCanceledException) { return DeepSeekError("连接 DeepSeek API 超时"); }
        catch (HttpRequestException) { return DeepSeekError("无法连接 DeepSeek API"); }
        catch (Exception exception) when (exception is InvalidDataException or JsonException or IOException)
        {
            return DeepSeekError("DeepSeek 余额响应格式无法识别");
        }
    }

    internal static string? ResolveAgyExecutable(string? configuredPath) =>
        ResolveAgyExecutable(configuredPath, Environment.GetEnvironmentVariable("PATH"), DefaultAgyCandidatePaths());

    internal static string? ResolveAgyExecutable(string? configuredPath, string? pathVariable, IEnumerable<string>? fallbackPaths)
    {
        if (!string.IsNullOrWhiteSpace(configuredPath))
        {
            var full = Path.GetFullPath(configuredPath.Trim());
            return IsSupportedExecutable(full) ? full : null;
        }
        foreach (var rawDirectory in (pathVariable ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            var directory = rawDirectory.Trim().Trim('"');
            if (directory.Length == 0) continue;
            foreach (var name in new[] { "agy.exe", "agy.cmd", "agy.bat" })
            {
                try
                {
                    var candidate = Path.Combine(directory, name);
                    if (IsSupportedExecutable(candidate)) return Path.GetFullPath(candidate);
                }
                catch (ArgumentException) { }
            }
        }
        if (fallbackPaths is not null)
        {
            foreach (var candidate in fallbackPaths)
            {
                if (string.IsNullOrWhiteSpace(candidate)) continue;
                try
                {
                    var full = Path.GetFullPath(candidate);
                    if (IsSupportedExecutable(full)) return full;
                }
                catch (ArgumentException) { }
            }
        }
        return null;
    }

    private static IEnumerable<string> DefaultAgyCandidatePaths()
    {
        var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (!string.IsNullOrWhiteSpace(localAppData))
            yield return Path.Combine(localAppData, "agy", "bin", "agy.exe");
        var userProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (!string.IsNullOrWhiteSpace(userProfile))
        {
            yield return Path.Combine(userProfile, ".local", "bin", "agy.exe");
            yield return Path.Combine(userProfile, ".antigravity", "bin", "agy.exe");
        }
    }

    internal static bool IsSupportedExecutable(string path)
    {
        if (!File.Exists(path)) return false;
        var extension = Path.GetExtension(path);
        if (!extension.Equals(".exe", StringComparison.OrdinalIgnoreCase) &&
            !extension.Equals(".cmd", StringComparison.OrdinalIgnoreCase) &&
            !extension.Equals(".bat", StringComparison.OrdinalIgnoreCase))
            return false;
        if (!extension.Equals(".exe", StringComparison.OrdinalIgnoreCase) &&
            path.IndexOfAny(UnsafeBatchPathCharacters) >= 0)
            return false;
        return true;
    }

    private static async Task<string> ReadBoundedUtf8Async(HttpContent content, CancellationToken cancellationToken)
    {
        await using var stream = await content.ReadAsStreamAsync(cancellationToken);
        using var memory = new MemoryStream();
        var buffer = new byte[8192];
        int read;
        while ((read = await stream.ReadAsync(buffer, cancellationToken)) > 0)
        {
            if (memory.Length + read > MaximumResponseBytes) throw new InvalidDataException("响应体过大。");
            memory.Write(buffer, 0, read);
        }
        return Encoding.UTF8.GetString(memory.ToArray());
    }

    internal static async Task<CliCommandResult> RunProcessAsync(string executable, string[] arguments, CancellationToken cancellationToken)
    {
        var startInfo = new ProcessStartInfo
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8
        };
        if (Path.GetExtension(executable).Equals(".exe", StringComparison.OrdinalIgnoreCase))
        {
            startInfo.FileName = executable;
            foreach (var argument in arguments) startInfo.ArgumentList.Add(argument);
        }
        else
        {
            if (executable.IndexOfAny(UnsafeBatchPathCharacters) >= 0)
                throw new ArgumentException("脚本路径包含不安全字符。");
            var comspec = Path.Combine(Environment.SystemDirectory, "cmd.exe");
            startInfo.FileName = comspec;
            startInfo.Arguments = $"/d /s /c \"\"{executable}\" {string.Join(' ', arguments)}\"";
        }
        using var process = new Process { StartInfo = startInfo };
        if (!process.Start()) throw new InvalidOperationException("无法启动 agy 进程。");
        try
        {
            var outputTask = ReadBoundedTextAsync(process.StandardOutput, cancellationToken);
            var errorTask = ReadBoundedTextAsync(process.StandardError, cancellationToken);
            await process.WaitForExitAsync(cancellationToken);
            await Task.WhenAll(outputTask, errorTask);
            return new(process.ExitCode, outputTask.Result, errorTask.Result);
        }
        catch
        {
            try { if (!process.HasExited) process.Kill(entireProcessTree: true); } catch { }
            throw;
        }
    }

    private static async Task<string> ReadBoundedTextAsync(StreamReader reader, CancellationToken cancellationToken)
    {
        var builder = new StringBuilder();
        var buffer = new char[4096];
        int read;
        while ((read = await reader.ReadAsync(buffer.AsMemory(), cancellationToken)) > 0)
        {
            if (builder.Length < MaximumResponseBytes)
            {
                var remaining = MaximumResponseBytes - builder.Length;
                builder.Append(buffer, 0, Math.Min(read, remaining));
            }
        }
        return builder.ToString();
    }

    private static GeminiQuotaSnapshot GeminiError(string message) =>
        new(AiProviderState.Error, null, null, null, null, null, null, message);

    private static DeepSeekBalanceSnapshot DeepSeekError(string message) =>
        new(AiProviderState.Error, null, null, null, null, null, message);

    public void Dispose() => _client.Dispose();
}

/// <summary>Offline placeholder source for demo mode: never executes external CLI or calls network APIs.</summary>
public sealed class UnavailableAiUsageSource : IAiUsageSource
{
    public Task<AiUsageSnapshot> ReadAsync(AiUsageWidgetSettings settings, CancellationToken cancellationToken = default) =>
        Task.FromResult(new AiUsageSnapshot(
            settings.GeminiEnabled
                ? new(AiProviderState.Error, null, null, null, null, null, null, "演示模式不查询真实配额")
                : new(AiProviderState.Disabled, null, null, null, null, null, null, null),
            settings.DeepSeekEnabled
                ? new(AiProviderState.Error, null, null, null, null, null, "演示模式不查询真实余额")
                : new(AiProviderState.Disabled, null, null, null, null, null, null),
            null));

    public void Dispose() { }
}

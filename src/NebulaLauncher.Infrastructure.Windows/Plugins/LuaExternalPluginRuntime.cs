using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using MoonSharp.Interpreter;
using NebulaLauncher.Application.Contracts;
using NebulaLauncher.Application.Plugins;
using NebulaLauncher.Core.Plugins;
using NebulaLauncher.Infrastructure.Windows.Widgets;

namespace NebulaLauncher.Infrastructure.Windows.Plugins;

/// <summary>
/// Executes external Lua plugins inside a restricted MoonSharp sandbox.
/// Network and CLI access are denied by default and granted strictly according to
/// the plugin manifest allowlist after explicit user permission approval.
/// Secrets are substituted in C# and never exposed to Lua scripts.
/// </summary>
public sealed partial class LuaExternalPluginRuntime : IExternalPluginRuntime
{
    private const int ModuleInstructionBudget = 30_000;
    private const int RenderInstructionBudget = 60_000;
    private const long MaximumScriptBytes = 256 * 1024;
    private const int MaximumResponseBytes = 256 * 1024;
    private const int MaximumJsonDepth = 24;
    private const int MaximumHttpCallsPerRender = 6;
    private const int MaximumCliCallsPerRender = 4;
    private static readonly TimeSpan HttpTimeout = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan CliTimeout = TimeSpan.FromSeconds(12);

    private readonly ISecretProtector _secrets;
    private readonly HttpClient _client;
    private readonly Func<string, string[], CancellationToken, Task<CliCommandResult>> _runCommand;
    private readonly Func<string, string?, string?> _resolveExecutable;
    private readonly TimeProvider _time;

    [GeneratedRegex(@"\{\{secret:([a-zA-Z0-9][a-zA-Z0-9._-]{0,47})\}\}", RegexOptions.CultureInvariant)]
    private static partial Regex SecretTokenPattern();

    public LuaExternalPluginRuntime(
        ISecretProtector secrets,
        HttpMessageHandler? httpHandler = null,
        Func<string, string[], CancellationToken, Task<CliCommandResult>>? commandRunner = null,
        Func<string, string?, string?>? executableResolver = null,
        TimeProvider? timeProvider = null)
    {
        ArgumentNullException.ThrowIfNull(secrets);
        _secrets = secrets;
        _client = new HttpClient(httpHandler ?? new HttpClientHandler { AllowAutoRedirect = false })
        {
            Timeout = Timeout.InfiniteTimeSpan
        };
        _runCommand = commandRunner ?? WindowsAiUsageSource.RunProcessAsync;
        _resolveExecutable = executableResolver ?? ResolveExecutable;
        _time = timeProvider ?? TimeProvider.System;
    }

    public Task<PluginCardDisplay> ExecuteAsync(
        InstalledExternalPlugin plugin,
        ExternalPluginInstanceState state,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(plugin);
        ArgumentNullException.ThrowIfNull(state);
        return Task.Run(() => ExecuteCore(plugin, state, cancellationToken), cancellationToken);
    }

    private PluginCardDisplay ExecuteCore(
        InstalledExternalPlugin plugin,
        ExternalPluginInstanceState state,
        CancellationToken cancellationToken)
    {
        var fallbackTitle = SanitizeText(state.Title, 60) ?? SanitizeText(plugin.Manifest.Name, 60) ?? plugin.Manifest.Id;
        var permissionsApproved = plugin.Manifest.Permissions.IsEmpty ||
            string.Equals(state.ApprovedPermissionFingerprint, plugin.PermissionFingerprint, StringComparison.Ordinal);
        if (!permissionsApproved)
            return PluginCardDisplay.ErrorDisplay(fallbackTitle, "插件权限已变更或尚未确认，请在“组件装配”中重新确认后启用。");

        string source;
        try
        {
            source = ReadScriptSource(plugin.EntryScriptPath);
        }
        catch (Exception exception) when (exception is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            return PluginCardDisplay.ErrorDisplay(fallbackTitle, "无法读取插件脚本：" + exception.Message);
        }

        try
        {
            var script = new Script(CoreModules.Basic | CoreModules.Math | CoreModules.String | CoreModules.Table);
            script.Globals.Set("print", DynValue.Nil);
            script.Globals.Set("collectgarbage", DynValue.Nil);

            var chunk = script.LoadString(source, null, "nebula-plugin-" + plugin.Manifest.Id);
            var exportsValue = RunCoroutine(script, chunk, ModuleInstructionBudget);
            if (exportsValue.Type != DataType.Table)
                return PluginCardDisplay.ErrorDisplay(fallbackTitle, "插件脚本必须返回包含 render 函数的表。");
            var renderFunction = exportsValue.Table.Get("render");
            if (renderFunction.Type != DataType.Function)
                return PluginCardDisplay.ErrorDisplay(fallbackTitle, "插件脚本缺少 render(ctx) 函数。");

            var context = BuildContext(script, plugin, state, fallbackTitle, cancellationToken);
            var result = RunCoroutine(script, renderFunction, RenderInstructionBudget, DynValue.NewTable(context));
            return ParseDisplay(result, fallbackTitle);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (ScriptRuntimeException exception)
        {
            return PluginCardDisplay.ErrorDisplay(fallbackTitle, "插件脚本运行异常：" + SanitizeInline(exception.DecoratedMessage ?? exception.Message, 140));
        }
        catch (SyntaxErrorException exception)
        {
            return PluginCardDisplay.ErrorDisplay(fallbackTitle, "插件脚本语法错误：" + SanitizeInline(exception.DecoratedMessage ?? exception.Message, 140));
        }
        catch (Exception exception) when (exception is InvalidDataException or InvalidOperationException or ArgumentException)
        {
            return PluginCardDisplay.ErrorDisplay(fallbackTitle, "插件执行受限：" + SanitizeInline(exception.Message, 140));
        }
    }

    private Table BuildContext(
        Script script,
        InstalledExternalPlugin plugin,
        ExternalPluginInstanceState state,
        string title,
        CancellationToken cancellationToken)
    {
        var now = _time.GetUtcNow();
        var ctx = new Table(script);
        ctx.Set("plugin_id", DynValue.NewString(plugin.Manifest.Id));
        ctx.Set("title", DynValue.NewString(title));
        ctx.Set("now_utc", DynValue.NewString(now.ToString("O", CultureInfo.InvariantCulture)));
        ctx.Set("now_unix", DynValue.NewNumber(now.ToUnixTimeSeconds()));
        ctx.Set("refresh_seconds", DynValue.NewNumber(ExternalPluginController.ResolveRefreshIntervalSeconds(plugin.Manifest, state)));

        var settingsTable = new Table(script);
        var secretKeys = new HashSet<string>(StringComparer.Ordinal);
        foreach (var field in plugin.Manifest.Settings)
        {
            if (field.Type == ExternalPluginSettingType.Secret)
            {
                secretKeys.Add(field.Key);
                continue;
            }
            var raw = state.Settings is not null && state.Settings.TryGetValue(field.Key, out var stored)
                ? stored
                : field.Default ?? "";
            settingsTable.Set(field.Key, ConvertSettingValue(field, raw));
        }
        ctx.Set("settings", DynValue.NewTable(settingsTable));

        ctx.Set("has_secret", DynValue.NewCallback((_, args) =>
        {
            var key = args.Count > 0 && args[0].Type == DataType.String ? args[0].String : "";
            var exists = secretKeys.Contains(key) &&
                state.ProtectedSecrets is not null &&
                state.ProtectedSecrets.TryGetValue(key, out var cipher) &&
                !string.IsNullOrWhiteSpace(cipher);
            return DynValue.NewBoolean(exists);
        }));

        ctx.Set("parse_iso_unix", DynValue.NewCallback((_, args) =>
        {
            if (args.Count == 0 || args[0].Type != DataType.String) return DynValue.Nil;
            if (DateTimeOffset.TryParse(args[0].String, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var parsed))
                return DynValue.NewNumber(parsed.ToUnixTimeSeconds());
            return DynValue.Nil;
        }));

        ctx.Set("json_parse", DynValue.NewCallback((_, args) =>
        {
            if (args.Count == 0 || args[0].Type != DataType.String)
                return DynValue.NewTuple(DynValue.Nil, DynValue.NewString("输入不是 JSON 字符串"));
            var rawJson = args[0].String;
            if (rawJson.Length > MaximumResponseBytes)
                return DynValue.NewTuple(DynValue.Nil, DynValue.NewString("JSON 文本超过大小限制"));
            try
            {
                using var document = JsonDocument.Parse(rawJson, new JsonDocumentOptions { MaxDepth = MaximumJsonDepth });
                return DynValue.NewTuple(JsonToDynValue(script, document.RootElement, 0), DynValue.Nil);
            }
            catch (Exception exception) when (exception is JsonException or InvalidDataException)
            {
                return DynValue.NewTuple(DynValue.Nil, DynValue.NewString(SanitizeInline(exception.Message, 100)));
            }
        }));

        var httpCalls = 0;
        ctx.Set("http_get", DynValue.NewCallback((_, args) =>
        {
            if (++httpCalls > MaximumHttpCallsPerRender)
                return ErrorResultTable(script, 0, "超出单次刷新 HTTPS 请求次数上限");
            var url = args.Count > 0 && args[0].Type == DataType.String ? args[0].String.Trim() : "";
            var headersTable = args.Count > 1 && args[1].Type == DataType.Table ? args[1].Table : null;
            return ExecuteHttpGet(script, plugin.Manifest, state, secretKeys, url, headersTable, cancellationToken);
        }));

        var cliCalls = 0;
        ctx.Set("cli_run", DynValue.NewCallback((_, args) =>
        {
            if (++cliCalls > MaximumCliCallsPerRender)
                return CliResultTable(script, false, -1, "", "", "超出单次刷新命令执行次数上限");
            var cliId = args.Count > 0 && args[0].Type == DataType.String ? args[0].String.Trim() : "";
            var cliArgs = ReadStringArray(args.Count > 1 ? args[1] : DynValue.Nil);
            return ExecuteCliRun(script, plugin.Manifest, state, cliId, cliArgs, cancellationToken);
        }));

        return ctx;
    }

    private DynValue ExecuteHttpGet(
        Script script,
        ExternalPluginManifest manifest,
        ExternalPluginInstanceState state,
        HashSet<string> secretKeys,
        string url,
        Table? headersTable,
        CancellationToken cancellationToken)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var requestUri) ||
            !string.Equals(requestUri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
            return ErrorResultTable(script, 0, "仅允许访问 HTTPS 地址");
        if (!IsHttpsUrlPermitted(requestUri, manifest.Permissions.Https))
            return ErrorResultTable(script, 0, "请求地址未在插件权限白名单中声明");

        using var request = new HttpRequestMessage(HttpMethod.Get, requestUri);
        if (headersTable is not null)
        {
            foreach (var pair in headersTable.Pairs)
            {
                if (pair.Key.Type != DataType.String || pair.Value.Type != DataType.String) continue;
                var headerName = pair.Key.String.Trim();
                if (headerName.Length == 0 || headerName.Any(char.IsControl))
                    return ErrorResultTable(script, 0, "请求头名称无效");
                if (!TrySubstituteSecrets(pair.Value.String, state, secretKeys, out var resolvedValue, out var secretError))
                    return ErrorResultTable(script, 0, secretError ?? "secret_error");
                if (resolvedValue.Any(char.IsControl))
                    return ErrorResultTable(script, 0, "请求头值包含非法控制字符");
                if (!request.Headers.TryAddWithoutValidation(headerName, resolvedValue))
                    return ErrorResultTable(script, 0, "无法设置请求头：" + headerName);
            }
        }

        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(HttpTimeout);
            using var response = _client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token).GetAwaiter().GetResult();
            var body = ReadBoundedUtf8Async(response.Content, timeout.Token).GetAwaiter().GetResult();
            var table = new Table(script);
            table.Set("ok", DynValue.NewBoolean(response.IsSuccessStatusCode));
            table.Set("status", DynValue.NewNumber((int)response.StatusCode));
            table.Set("body", DynValue.NewString(body));
            table.Set("error", response.IsSuccessStatusCode ? DynValue.Nil : DynValue.NewString($"HTTP {(int)response.StatusCode}"));
            return DynValue.NewTable(table);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch (OperationCanceledException) { return ErrorResultTable(script, 0, "timeout"); }
        catch (HttpRequestException) { return ErrorResultTable(script, 0, "network_error"); }
        catch (Exception exception) when (exception is InvalidDataException or IOException)
        {
            return ErrorResultTable(script, 0, SanitizeInline(exception.Message, 80));
        }
    }

    private DynValue ExecuteCliRun(
        Script script,
        ExternalPluginManifest manifest,
        ExternalPluginInstanceState state,
        string cliId,
        string[] cliArgs,
        CancellationToken cancellationToken)
    {
        var permission = manifest.Permissions.Cli
            .FirstOrDefault(item => string.Equals(item.Id, cliId, StringComparison.OrdinalIgnoreCase));
        if (permission is null)
            return CliResultTable(script, false, -1, "", "", "cli_not_permitted");

        var argsAllowed = permission.AllowedArgs.Any(allowed =>
            allowed.Count == cliArgs.Length &&
            allowed.Zip(cliArgs, (expected, actual) => string.Equals(expected, actual, StringComparison.Ordinal)).All(match => match));
        if (!argsAllowed)
            return CliResultTable(script, false, -1, "", "", "cli_args_not_permitted");

        string? configuredPath = null;
        if (!string.IsNullOrWhiteSpace(permission.PathSettingKey) &&
            state.Settings is not null &&
            state.Settings.TryGetValue(permission.PathSettingKey, out var customPath) &&
            !string.IsNullOrWhiteSpace(customPath))
        {
            configuredPath = customPath.Trim();
        }

        var executable = _resolveExecutable(permission.Executable, configuredPath);
        if (string.IsNullOrWhiteSpace(executable))
            return CliResultTable(script, false, -1, "", "", string.IsNullOrWhiteSpace(configuredPath) ? "not_found" : "configured_path_invalid");

        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(CliTimeout);
            var result = _runCommand(executable, cliArgs, timeout.Token).GetAwaiter().GetResult();
            return CliResultTable(script, result.ExitCode == 0, result.ExitCode, result.StandardOutput, result.StandardError,
                result.ExitCode == 0 ? null : $"exit_{result.ExitCode}");
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch (OperationCanceledException) { return CliResultTable(script, false, -1, "", "", "timeout"); }
        catch (Exception exception) when (exception is Win32Exception or IOException or ArgumentException or InvalidOperationException)
        {
            return CliResultTable(script, false, -1, "", "", SanitizeInline(exception.Message, 100));
        }
    }

    internal static bool IsHttpsUrlPermitted(Uri requestUri, IReadOnlyList<string>? allowlist)
    {
        if (allowlist is null || allowlist.Count == 0) return false;
        if (!string.Equals(requestUri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase) ||
            !string.IsNullOrEmpty(requestUri.UserInfo))
            return false;

        foreach (var rawAllowed in allowlist)
        {
            if (string.IsNullOrWhiteSpace(rawAllowed)) continue;
            var trimmed = rawAllowed.Trim();
            var isPrefixWildcard = trimmed.EndsWith("/*", StringComparison.Ordinal);
            var baseUrl = isPrefixWildcard ? trimmed[..^1] : trimmed;
            if (!Uri.TryCreate(baseUrl, UriKind.Absolute, out var allowedUri) ||
                !string.Equals(allowedUri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
                continue;
            if (!string.Equals(requestUri.Host, allowedUri.Host, StringComparison.OrdinalIgnoreCase) ||
                requestUri.Port != allowedUri.Port)
                continue;

            var allowedPath = allowedUri.AbsolutePath;
            var requestPath = requestUri.AbsolutePath;
            if (isPrefixWildcard || allowedPath.EndsWith('/'))
            {
                if (requestPath.StartsWith(allowedPath, StringComparison.Ordinal))
                    return true;
            }
            else if (string.Equals(requestPath, allowedPath, StringComparison.Ordinal))
            {
                if (string.IsNullOrEmpty(allowedUri.Query) ||
                    string.Equals(requestUri.Query, allowedUri.Query, StringComparison.Ordinal))
                    return true;
            }
        }
        return false;
    }

    private bool TrySubstituteSecrets(
        string template,
        ExternalPluginInstanceState state,
        HashSet<string> secretKeys,
        out string resolved,
        out string? error)
    {
        string? failure = null;
        resolved = SecretTokenPattern().Replace(template, match =>
        {
            var key = match.Groups[1].Value;
            if (!secretKeys.Contains(key))
            {
                failure ??= "undeclared_secret";
                return "";
            }
            if (state.ProtectedSecrets is null || !state.ProtectedSecrets.TryGetValue(key, out var cipher) || string.IsNullOrWhiteSpace(cipher))
            {
                failure ??= "missing_secret";
                return "";
            }
            try
            {
                var plain = _secrets.Unprotect(cipher);
                if (string.IsNullOrWhiteSpace(plain))
                {
                    failure ??= "missing_secret";
                    return "";
                }
                return plain;
            }
            catch (Exception exception) when (exception is CryptographicException or FormatException)
            {
                failure ??= "secret_decrypt_failed";
                return "";
            }
        });
        error = failure;
        return failure is null;
    }

    private static string? ResolveExecutable(string executableName, string? configuredPath)
    {
        if (string.Equals(executableName, "agy", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(executableName, "agy.exe", StringComparison.OrdinalIgnoreCase))
            return WindowsAiUsageSource.ResolveAgyExecutable(configuredPath);

        if (!string.IsNullOrWhiteSpace(configuredPath))
        {
            try
            {
                var full = Path.GetFullPath(configuredPath.Trim());
                return WindowsAiUsageSource.IsSupportedExecutable(full) ? full : null;
            }
            catch (ArgumentException) { return null; }
        }

        var pathVar = Environment.GetEnvironmentVariable("PATH") ?? "";
        var hasExtension = !string.IsNullOrEmpty(Path.GetExtension(executableName));
        var candidates = hasExtension
            ? new[] { executableName }
            : new[] { executableName + ".exe", executableName + ".cmd", executableName + ".bat" };
        foreach (var rawDirectory in pathVar.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            var directory = rawDirectory.Trim().Trim('"');
            if (directory.Length == 0) continue;
            foreach (var candidateName in candidates)
            {
                try
                {
                    var candidate = Path.Combine(directory, candidateName);
                    if (WindowsAiUsageSource.IsSupportedExecutable(candidate)) return Path.GetFullPath(candidate);
                }
                catch (ArgumentException) { }
            }
        }
        return null;
    }

    private static DynValue ConvertSettingValue(ExternalPluginSettingField field, string raw)
    {
        return field.Type switch
        {
            ExternalPluginSettingType.Boolean => DynValue.NewBoolean(
                string.Equals(raw, "true", StringComparison.OrdinalIgnoreCase) || raw == "1"),
            ExternalPluginSettingType.Integer => DynValue.NewNumber(
                int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed)
                    ? ClampInt(parsed, field.Min, field.Max)
                    : (int.TryParse(field.Default, NumberStyles.Integer, CultureInfo.InvariantCulture, out var fallback) ? fallback : 0)),
            _ => DynValue.NewString(SanitizeInline(raw, 260))
        };
    }

    private static int ClampInt(int value, int? min, int? max)
    {
        if (min is { } lo && value < lo) value = lo;
        if (max is { } hi && value > hi) value = hi;
        return value;
    }

    private static DynValue JsonToDynValue(Script script, JsonElement element, int depth)
    {
        if (depth > MaximumJsonDepth) throw new InvalidDataException("JSON 嵌套层级过深。");
        switch (element.ValueKind)
        {
            case JsonValueKind.Object:
                var obj = new Table(script);
                foreach (var prop in element.EnumerateObject())
                    obj.Set(prop.Name, JsonToDynValue(script, prop.Value, depth + 1));
                return DynValue.NewTable(obj);
            case JsonValueKind.Array:
                var arr = new Table(script);
                var index = 1;
                foreach (var item in element.EnumerateArray())
                    arr.Set(index++, JsonToDynValue(script, item, depth + 1));
                return DynValue.NewTable(arr);
            case JsonValueKind.String:
                return DynValue.NewString(element.GetString() ?? "");
            case JsonValueKind.Number:
                return element.TryGetDouble(out var d) && double.IsFinite(d) ? DynValue.NewNumber(d) : DynValue.Nil;
            case JsonValueKind.True:
                return DynValue.NewBoolean(true);
            case JsonValueKind.False:
                return DynValue.NewBoolean(false);
            default:
                return DynValue.Nil;
        }
    }

    private static PluginCardDisplay ParseDisplay(DynValue result, string fallbackTitle)
    {
        if (result.Type != DataType.Table)
            throw new InvalidDataException("插件 render(ctx) 必须返回表格。");
        var table = result.Table;
        var title = OptionalText(table.Get("title"), 60) ?? fallbackTitle;
        var footer = OptionalText(table.Get("footer"), 80) ?? "";
        var warning = table.Get("warning").Type == DataType.Boolean && table.Get("warning").Boolean;
        var error = OptionalText(table.Get("error"), 160);

        var sections = new List<PluginCardSection>();
        var sectionsValue = table.Get("sections");
        if (sectionsValue.Type == DataType.Table)
        {
            var count = Math.Min(sectionsValue.Table.Length, PluginCardDisplay.MaximumSections);
            for (var index = 1; index <= count; index++)
            {
                var item = sectionsValue.Table.Get(index);
                if (item.Type != DataType.Table) continue;
                var row = item.Table;
                var label = OptionalText(row.Get("label"), 32) ?? "";
                var primary = OptionalText(row.Get("primary"), 48) ?? "—";
                var secondary = OptionalText(row.Get("secondary"), 140) ?? "";
                var badge = OptionalText(row.Get("badge"), 40) ?? "";
                double? progress = null;
                var progValue = row.Get("progress");
                if (progValue.Type == DataType.Number && double.IsFinite(progValue.Number))
                    progress = Math.Clamp(progValue.Number, 0, 1);
                var sectionWarning = row.Get("warning").Type == DataType.Boolean && row.Get("warning").Boolean;
                sections.Add(new(label, primary, secondary, badge, progress, sectionWarning));
            }
        }
        return new(title, sections, footer, warning, error);
    }

    private static DynValue RunCoroutine(Script script, DynValue function, int budget, params DynValue[] arguments)
    {
        var coroutine = script.CreateCoroutine(function).Coroutine;
        coroutine.AutoYieldCounter = budget;
        var result = coroutine.Resume(arguments);
        if (coroutine.State != CoroutineState.Dead || result.Type == DataType.YieldRequest)
            throw new InvalidDataException("脚本指令数超过安全预算。");
        return result;
    }

    private static string ReadScriptSource(string entryScriptPath)
    {
        if (!File.Exists(entryScriptPath)) throw new FileNotFoundException("找不到插件入口脚本。", entryScriptPath);
        if ((File.GetAttributes(entryScriptPath) & FileAttributes.ReparsePoint) != 0)
            throw new InvalidDataException("拒绝加载符号链接脚本。");
        if (new FileInfo(entryScriptPath).Length > MaximumScriptBytes)
            throw new InvalidDataException("插件脚本体积超过 256 KB 限制。");
        return File.ReadAllText(entryScriptPath, Encoding.UTF8);
    }

    private static async Task<string> ReadBoundedUtf8Async(HttpContent content, CancellationToken cancellationToken)
    {
        await using var stream = await content.ReadAsStreamAsync(cancellationToken);
        using var memory = new MemoryStream();
        var buffer = new byte[8192];
        int read;
        while ((read = await stream.ReadAsync(buffer, cancellationToken)) > 0)
        {
            if (memory.Length + read > MaximumResponseBytes) throw new InvalidDataException("HTTP 响应体积超过 256 KB 限制。");
            memory.Write(buffer, 0, read);
        }
        return Encoding.UTF8.GetString(memory.ToArray());
    }

    private static string[] ReadStringArray(DynValue value)
    {
        if (value.Type != DataType.Table) return [];
        var list = new List<string>(value.Table.Length);
        for (var i = 1; i <= value.Table.Length; i++)
        {
            var item = value.Table.Get(i);
            if (item.Type == DataType.String) list.Add(item.String);
        }
        return list.ToArray();
    }

    private static DynValue ErrorResultTable(Script script, int status, string error)
    {
        var table = new Table(script);
        table.Set("ok", DynValue.NewBoolean(false));
        table.Set("status", DynValue.NewNumber(status));
        table.Set("body", DynValue.NewString(""));
        table.Set("error", DynValue.NewString(error));
        return DynValue.NewTable(table);
    }

    private static DynValue CliResultTable(Script script, bool ok, int exitCode, string stdout, string stderr, string? error)
    {
        var table = new Table(script);
        table.Set("ok", DynValue.NewBoolean(ok));
        table.Set("exit_code", DynValue.NewNumber(exitCode));
        table.Set("stdout", DynValue.NewString(stdout));
        table.Set("stderr", DynValue.NewString(stderr));
        table.Set("error", error is null ? DynValue.Nil : DynValue.NewString(error));
        return DynValue.NewTable(table);
    }

    private static string? OptionalText(DynValue value, int maxLength)
    {
        if (value.Type != DataType.String) return null;
        return SanitizeText(value.String, maxLength);
    }

    private static string? SanitizeText(string? raw, int maxLength)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        var clean = SanitizeInline(raw, maxLength);
        return clean.Length == 0 ? null : clean;
    }

    private static string SanitizeInline(string? raw, int maxLength)
    {
        if (string.IsNullOrEmpty(raw)) return "";
        var chars = raw.Trim().Select(ch => char.IsControl(ch) ? ' ' : ch).ToArray();
        var clean = new string(chars).Trim();
        return clean.Length <= maxLength ? clean : clean[..maxLength];
    }

    public void Dispose() => _client.Dispose();
}

/// <summary>Offline runtime used in --demo mode; never calls external HTTP or CLI.</summary>
public sealed class UnavailableExternalPluginRuntime : IExternalPluginRuntime
{
    public Task<PluginCardDisplay> ExecuteAsync(
        InstalledExternalPlugin plugin,
        ExternalPluginInstanceState state,
        CancellationToken cancellationToken = default)
    {
        var title = string.IsNullOrWhiteSpace(state.Title) ? plugin.Manifest.Name : state.Title;
        return Task.FromResult(PluginCardDisplay.ErrorDisplay(title, "演示模式不执行外部插件。"));
    }

    public void Dispose() { }
}

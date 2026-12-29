using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace NebulaLauncher.Core.Plugins;

public enum ExternalPluginPlacement
{
    Desktop = 0,
    Floating = 1
}

public enum ExternalPluginSettingType
{
    Text = 0,
    Integer = 1,
    Boolean = 2,
    Select = 3,
    Secret = 4
}

public sealed record ExternalPluginCliPermission
{
    public string Id { get; init; } = "";
    public string Executable { get; init; } = "";
    public string? PathSettingKey { get; init; }
    public IReadOnlyList<IReadOnlyList<string>> AllowedArgs { get; init; } = [];
    [JsonExtensionData] public Dictionary<string, JsonElement>? AdditionalData { get; init; }
}

public sealed record ExternalPluginPermissions
{
    public IReadOnlyList<string> Https { get; init; } = [];
    public IReadOnlyList<ExternalPluginCliPermission> Cli { get; init; } = [];
    [JsonExtensionData] public Dictionary<string, JsonElement>? AdditionalData { get; init; }

    public bool IsEmpty => (Https is null || Https.Count == 0) && (Cli is null || Cli.Count == 0);

    public string ComputeFingerprint()
    {
        var sb = new StringBuilder();
        foreach (var url in (Https ?? []).OrderBy(x => x, StringComparer.OrdinalIgnoreCase))
            sb.Append("https:").Append(url.Trim()).Append('\n');
        foreach (var cli in (Cli ?? []).OrderBy(x => x.Id, StringComparer.OrdinalIgnoreCase))
        {
            sb.Append("cli:").Append(cli.Id.Trim()).Append('|').Append(cli.Executable.Trim())
              .Append('|').Append(cli.PathSettingKey?.Trim() ?? "").Append('\n');
            foreach (var args in (cli.AllowedArgs ?? [])
                .Select(list => string.Join("\u001F", list))
                .OrderBy(x => x, StringComparer.Ordinal))
            {
                sb.Append("  args:").Append(args).Append('\n');
            }
        }
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(sb.ToString()))).ToLowerInvariant();
    }

    public IReadOnlyList<string> DescribePermissions()
    {
        var items = new List<string>();
        foreach (var url in Https ?? [])
            items.Add("HTTPS 请求：" + url);
        foreach (var cli in Cli ?? [])
        {
            var argForms = (cli.AllowedArgs ?? []).Select(args => cli.Executable + (args.Count > 0 ? " " + string.Join(' ', args) : ""));
            items.Add("只读命令：" + string.Join("；", argForms));
        }
        if (items.Count == 0) items.Add("纯离线本地运行（无网络或外部命令权限）");
        return items;
    }
}

public sealed record ExternalPluginSettingField
{
    public string Key { get; init; } = "";
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public ExternalPluginSettingType Type { get; init; } = ExternalPluginSettingType.Text;
    public string Label { get; init; } = "";
    public string Default { get; init; } = "";
    public string? Description { get; init; }
    public int? Min { get; init; }
    public int? Max { get; init; }
    public IReadOnlyList<string> Options { get; init; } = [];
    [JsonExtensionData] public Dictionary<string, JsonElement>? AdditionalData { get; init; }
}

public sealed record ExternalPluginManifest
{
    public const int CurrentSchemaVersion = 1;
    public const int MinimumRefreshSeconds = 10;
    public const int MaximumRefreshSeconds = 86400;
    public const double MinimumWidth = 220;
    public const double MaximumWidth = 640;
    public const double MinimumHeight = 120;
    public const double MaximumHeight = 520;
    public const int MaximumSettingsCount = 24;

    public int SchemaVersion { get; init; } = CurrentSchemaVersion;
    public string Id { get; init; } = "";
    public string Name { get; init; } = "";
    public string Version { get; init; } = "1.0.0";
    public string Description { get; init; } = "";
    public string Author { get; init; } = "";
    public string Entry { get; init; } = "plugin.lua";
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public ExternalPluginPlacement Placement { get; init; } = ExternalPluginPlacement.Desktop;
    public double DefaultWidth { get; init; } = 360;
    public double DefaultHeight { get; init; } = 230;
    public int RefreshIntervalSeconds { get; init; } = 900;
    public string? RefreshIntervalSettingKey { get; init; }
    public string? ReplacesBuiltInKind { get; init; }
    public ExternalPluginPermissions Permissions { get; init; } = new();
    public IReadOnlyList<ExternalPluginSettingField> Settings { get; init; } = [];
    [JsonExtensionData] public Dictionary<string, JsonElement>? AdditionalData { get; init; }
}

public sealed record ExternalPluginInstanceState
{
    public const double MinimumScale = 0.65;
    public const double MaximumScale = 1.75;

    public string PluginId { get; init; } = "";
    public bool IsVisible { get; init; }
    public string? Title { get; init; }
    public double? Left { get; init; }
    public double? Top { get; init; }
    public double Scale { get; init; } = 1;
    public string? ApprovedPermissionFingerprint { get; init; }
    public IReadOnlyDictionary<string, string> Settings { get; init; } = new Dictionary<string, string>(StringComparer.Ordinal);
    public IReadOnlyDictionary<string, string> ProtectedSecrets { get; init; } = new Dictionary<string, string>(StringComparer.Ordinal);
    [JsonExtensionData] public Dictionary<string, JsonElement>? AdditionalData { get; init; }

    public void Validate()
    {
        if (!ExternalPluginValidator.IsValidId(PluginId))
            throw new ArgumentException("外部插件标识无效。");
        if (!double.IsFinite(Scale) || Scale is < MinimumScale or > MaximumScale)
            throw new ArgumentOutOfRangeException(nameof(Scale), "外部插件缩放比例超出范围。");
        if (Left is { } left && !double.IsFinite(left))
            throw new ArgumentOutOfRangeException(nameof(Left), "外部插件横向位置无效。");
        if (Top is { } top && !double.IsFinite(top))
            throw new ArgumentOutOfRangeException(nameof(Top), "外部插件纵向位置无效。");
    }
}

public static partial class ExternalPluginValidator
{
    [GeneratedRegex("^[a-z0-9][a-z0-9._-]{0,63}$", RegexOptions.CultureInvariant)]
    private static partial Regex PluginIdPattern();

    [GeneratedRegex("^[a-zA-Z0-9][a-zA-Z0-9._-]{0,47}$", RegexOptions.CultureInvariant)]
    private static partial Regex SettingKeyPattern();

    public static bool IsValidId(string? id) => !string.IsNullOrWhiteSpace(id) && PluginIdPattern().IsMatch(id);

    public static void ValidateManifest(ExternalPluginManifest manifest)
    {
        ArgumentNullException.ThrowIfNull(manifest);
        if (manifest.SchemaVersion != ExternalPluginManifest.CurrentSchemaVersion)
            throw new InvalidDataException($"不支持的插件清单版本：{manifest.SchemaVersion}。");
        if (!IsValidId(manifest.Id))
            throw new InvalidDataException("插件 id 仅支持小写字母、数字及 . _ -，且长度不超过 64。");
        if (string.IsNullOrWhiteSpace(manifest.Name) || manifest.Name.Length > 60 || manifest.Name.Any(char.IsControl))
            throw new InvalidDataException("插件名称无效（1–60 个非控制字符）。");
        if (string.IsNullOrWhiteSpace(manifest.Version) || manifest.Version.Length > 32 || manifest.Version.Any(char.IsControl))
            throw new InvalidDataException("插件版本号无效。");
        if ((manifest.Description?.Length ?? 0) > 240 || (manifest.Description?.Any(char.IsControl) ?? false))
            throw new InvalidDataException("插件描述无效。");
        if (!IsValidRelativeScriptPath(manifest.Entry))
            throw new InvalidDataException("插件入口脚本必须为包内相对 .lua 路径。");
        if (!Enum.IsDefined(manifest.Placement))
            throw new InvalidDataException("插件窗口层级无效。");
        if (!double.IsFinite(manifest.DefaultWidth) || manifest.DefaultWidth is < ExternalPluginManifest.MinimumWidth or > ExternalPluginManifest.MaximumWidth ||
            !double.IsFinite(manifest.DefaultHeight) || manifest.DefaultHeight is < ExternalPluginManifest.MinimumHeight or > ExternalPluginManifest.MaximumHeight)
            throw new InvalidDataException("插件默认宽高超出允许范围。");
        if (manifest.RefreshIntervalSeconds is < ExternalPluginManifest.MinimumRefreshSeconds or > ExternalPluginManifest.MaximumRefreshSeconds)
            throw new InvalidDataException("插件刷新间隔应在 10 秒至 86400 秒之间。");

        ValidatePermissions(manifest.Permissions ?? new ExternalPluginPermissions());

        var settings = manifest.Settings ?? [];
        if (settings.Count > ExternalPluginManifest.MaximumSettingsCount)
            throw new InvalidDataException($"插件配置项过多（最多 {ExternalPluginManifest.MaximumSettingsCount} 项）。");
        var keys = new HashSet<string>(StringComparer.Ordinal);
        foreach (var field in settings)
        {
            if (field is null || string.IsNullOrWhiteSpace(field.Key) || !SettingKeyPattern().IsMatch(field.Key))
                throw new InvalidDataException("插件配置键名无效。");
            if (!keys.Add(field.Key))
                throw new InvalidDataException($"插件配置键重复：{field.Key}。");
            if (!Enum.IsDefined(field.Type))
                throw new InvalidDataException($"插件配置类型无效：{field.Key}。");
            if (string.IsNullOrWhiteSpace(field.Label) || field.Label.Length > 80 || field.Label.Any(char.IsControl))
                throw new InvalidDataException($"插件配置标题无效：{field.Key}。");
            if (field.Type == ExternalPluginSettingType.Integer && field.Min is { } min && field.Max is { } max && min > max)
                throw new InvalidDataException($"插件整数配置范围无效：{field.Key}。");
            if (field.Type == ExternalPluginSettingType.Select && (field.Options is null || field.Options.Count == 0))
                throw new InvalidDataException($"插件下拉配置缺少选项：{field.Key}。");
        }
        if (!string.IsNullOrWhiteSpace(manifest.RefreshIntervalSettingKey) && !keys.Contains(manifest.RefreshIntervalSettingKey))
            throw new InvalidDataException("插件刷新间隔配置键不存在于 settings 列表中。");
        foreach (var cli in manifest.Permissions?.Cli ?? [])
        {
            if (!string.IsNullOrWhiteSpace(cli.PathSettingKey) && !keys.Contains(cli.PathSettingKey))
                throw new InvalidDataException($"CLI 路径配置键不存在：{cli.PathSettingKey}。");
        }
    }

    public static bool IsValidRelativeScriptPath(string? relativePath)
    {
        if (string.IsNullOrWhiteSpace(relativePath) || relativePath.Length > 120) return false;
        if (relativePath.Contains(':') || relativePath.StartsWith('/') || relativePath.StartsWith('\\') || relativePath.Any(char.IsControl))
            return false;
        if (!relativePath.EndsWith(".lua", StringComparison.OrdinalIgnoreCase)) return false;
        var segments = relativePath.Replace('\\', '/').Split('/');
        return segments.All(segment => segment.Length > 0 && segment != "." && segment != "..");
    }

    private static void ValidatePermissions(ExternalPluginPermissions permissions)
    {
        foreach (var rawUrl in permissions.Https ?? [])
        {
            if (string.IsNullOrWhiteSpace(rawUrl) || !Uri.TryCreate(rawUrl.Trim(), UriKind.Absolute, out var uri) ||
                !string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase) ||
                string.IsNullOrWhiteSpace(uri.Host))
                throw new InvalidDataException($"插件 HTTPS 权限必须为合法的 https:// 地址：{rawUrl}");
        }
        var cliIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var cli in permissions.Cli ?? [])
        {
            if (cli is null || string.IsNullOrWhiteSpace(cli.Id) || !SettingKeyPattern().IsMatch(cli.Id) || !cliIds.Add(cli.Id))
                throw new InvalidDataException("插件 CLI 权限标识无效或重复。");
            if (string.IsNullOrWhiteSpace(cli.Executable) || cli.Executable.Length > 80 ||
                cli.Executable.IndexOfAny(['\\', '/', ':', '"', '&', '|', '<', '>', ';', '\r', '\n']) >= 0)
                throw new InvalidDataException($"插件 CLI 可执行文件名无效：{cli.Executable}");
            if (cli.AllowedArgs is null || cli.AllowedArgs.Count == 0)
                throw new InvalidDataException($"插件 CLI 权限必须声明白名单参数组：{cli.Id}");
            foreach (var argGroup in cli.AllowedArgs)
            {
                if (argGroup is null || argGroup.Any(arg => arg is null || arg.Any(char.IsControl)))
                    throw new InvalidDataException($"插件 CLI 参数白名单包含非法字符：{cli.Id}");
            }
        }
    }
}

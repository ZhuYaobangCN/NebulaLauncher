using System.Security.Cryptography;
using System.Text;
using NebulaLauncher.Core.Models;

namespace NebulaLauncher.Application.Catalog;

// A registered entrance has a stable identity independent of its package's versioned path.
public static class RegisteredApplicationIdentity
{
    public const string SourceId = "windows-registered-apps";
    public const string Prefix = "shell:AppsFolder\\";

    public static bool IsValidAppId(string? appId)
    {
        if (string.IsNullOrEmpty(appId) || appId.Length > 128) return false;
        var separator = appId.IndexOf('!');
        return separator > 0 && separator < appId.Length - 1 && appId.LastIndexOf('!') == separator &&
            appId.Where(c => c != '!').All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '_' or '-');
    }

    public static LaunchTarget CreateTarget(string appId)
    {
        if (!IsValidAppId(appId)) throw new ArgumentException("Windows 应用标识无效。", nameof(appId));
        return new(LaunchTargetKind.ShellItem, Prefix + appId);
    }

    public static bool TryGetAppId(LaunchTarget target, out string appId)
    {
        appId = "";
        if (target.Kind != LaunchTargetKind.ShellItem || !target.Value.StartsWith(Prefix, StringComparison.OrdinalIgnoreCase)) return false;
        var candidate = target.Value[Prefix.Length..];
        if (!IsValidAppId(candidate)) return false;
        appId = candidate;
        return true;
    }

    public static string ItemId(string appId)
    {
        _ = CreateTarget(appId);
        return "registered:" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(appId.ToUpperInvariant())));
    }
}

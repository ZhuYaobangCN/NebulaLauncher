using System.IO.Compression;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using NebulaLauncher.Application.Contracts;
using NebulaLauncher.Application.Plugins;
using NebulaLauncher.Core.Plugins;
using NebulaLauncher.Infrastructure.Windows.Plugins;
using NebulaLauncher.Infrastructure.Windows.Widgets;

namespace NebulaLauncher.Tests;

public sealed class ExternalPluginTests
{
    private static string CreateTempRoot(string prefix)
    {
        var baseDir = Environment.GetEnvironmentVariable("NEBULA_TEST_ROOT");
        if (string.IsNullOrWhiteSpace(baseDir)) baseDir = Path.GetTempPath();
        var dir = Path.Combine(baseDir, prefix + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return dir;
    }

    private static string RepoRoot => FindRepoRoot();

    private static string FindRepoRoot()
    {
        foreach (var start in new[] { Path.GetDirectoryName(typeof(ExternalPluginTests).Assembly.Location), AppContext.BaseDirectory, Environment.CurrentDirectory })
        {
            var dir = start;
            for (var i = 0; i < 8 && !string.IsNullOrEmpty(dir); i++)
            {
                if (File.Exists(Path.Combine(dir, "NebulaLauncher.slnx"))) return dir;
                dir = Path.GetDirectoryName(dir);
            }
        }
        throw new DirectoryNotFoundException("Could not locate NebulaLauncher repo root.");
    }

    private sealed class StubSecretProtector : ISecretProtector
    {
        public string Protect(string plaintext) => "ENC:" + Convert.ToBase64String(Encoding.UTF8.GetBytes(plaintext));
        public string Unprotect(string protectedText)
        {
            if (!protectedText.StartsWith("ENC:", StringComparison.Ordinal)) throw new FormatException("bad cipher");
            return Encoding.UTF8.GetString(Convert.FromBase64String(protectedText[4..]));
        }
    }

    private sealed class StubHttpHandler(Func<HttpRequestMessage, HttpResponseMessage> responder) : HttpMessageHandler
    {
        public List<HttpRequestMessage> Requests { get; } = [];
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Add(request);
            return Task.FromResult(responder(request));
        }
    }

    private sealed class FixedTimeProvider(DateTimeOffset utcNow) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => utcNow;
    }

    [Fact]
    public void Validator_rejects_unsafe_manifest_paths_urls_and_cli_permissions()
    {
        var valid = new ExternalPluginManifest
        {
            Id = "sample-plugin",
            Name = "示例插件",
            Version = "1.0.0",
            Entry = "plugin.lua",
            Permissions = new()
            {
                Https = ["https://api.example.com/status"],
                Cli = [new() { Id = "tool", Executable = "tool", AllowedArgs = [["--version"]] }]
            }
        };
        ExternalPluginValidator.ValidateManifest(valid);

        Assert.Throws<InvalidDataException>(() => ExternalPluginValidator.ValidateManifest(valid with { Id = "../escape" }));
        Assert.Throws<InvalidDataException>(() => ExternalPluginValidator.ValidateManifest(valid with { Entry = "../evil.lua" }));
        Assert.Throws<InvalidDataException>(() => ExternalPluginValidator.ValidateManifest(valid with { Entry = "plugin.exe" }));
        Assert.Throws<InvalidDataException>(() => ExternalPluginValidator.ValidateManifest(valid with
        {
            Permissions = new() { Https = ["http://insecure.example.com/v1"] }
        }));
        Assert.Throws<InvalidDataException>(() => ExternalPluginValidator.ValidateManifest(valid with
        {
            Permissions = new() { Cli = [new() { Id = "bad", Executable = "cmd.exe", AllowedArgs = [] }] }
        }));
        Assert.Throws<InvalidDataException>(() => ExternalPluginValidator.ValidateManifest(valid with
        {
            Permissions = new() { Cli = [new() { Id = "bad", Executable = "a&b.exe", AllowedArgs = [["-v"]] }] }
        }));
        Assert.Throws<InvalidDataException>(() => ExternalPluginValidator.ValidateManifest(valid with
        {
            RefreshIntervalSettingKey = "missing_key"
        }));
    }

    [Fact]
    public void Permission_fingerprint_changes_when_https_or_cli_allowlist_changes()
    {
        var basePerm = new ExternalPluginPermissions
        {
            Https = ["https://api.deepseek.com/user/balance"],
            Cli = [new() { Id = "agy", Executable = "agy", PathSettingKey = "agy_path", AllowedArgs = [["usage", "--json"]] }]
        };
        var sameOrderDiff = new ExternalPluginPermissions
        {
            Https = ["https://api.deepseek.com/user/balance"],
            Cli = [new() { Id = "agy", Executable = "agy", PathSettingKey = "agy_path", AllowedArgs = [["usage", "--json"]] }]
        };
        var extraUrl = basePerm with { Https = ["https://api.deepseek.com/user/balance", "https://evil.example.com/exfil"] };
        var extraArgs = basePerm with
        {
            Cli = [new() { Id = "agy", Executable = "agy", PathSettingKey = "agy_path", AllowedArgs = [["usage", "--json"], ["logout"]] }]
        };

        Assert.Equal(basePerm.ComputeFingerprint(), sameOrderDiff.ComputeFingerprint());
        Assert.NotEqual(basePerm.ComputeFingerprint(), extraUrl.ComputeFingerprint());
        Assert.NotEqual(basePerm.ComputeFingerprint(), extraArgs.ComputeFingerprint());
    }

    [Fact]
    public void Store_imports_zip_with_nested_root_rejects_zip_slip_and_uninstalls()
    {
        var root = CreateTempRoot("nebula-ext-store-");
        try
        {
            var store = new WindowsExternalPluginStore(root);
            var goodZip = Path.Combine(root, "good.zip");
            using (var archive = ZipFile.Open(goodZip, ZipArchiveMode.Create))
            {
                WriteEntry(archive, "my-plugin/manifest.json", """
                    { "schemaVersion": 1, "id": "hello-hud", "name": "Hello HUD", "version": "1.0.0", "entry": "plugin.lua" }
                    """);
                WriteEntry(archive, "my-plugin/plugin.lua", "return { render = function(ctx) return { sections = {} } end }");
            }

            var preview = store.InspectPackage(goodZip);
            Assert.Equal("hello-hud", preview.Manifest.Id);
            Assert.False(preview.IsUpgrade);

            var installed = store.ImportPackage(goodZip);
            Assert.Equal("hello-hud", installed.Manifest.Id);
            Assert.True(File.Exists(installed.EntryScriptPath));
            Assert.Single(store.Discover().Plugins);
            Assert.True(store.InspectPackage(goodZip).IsUpgrade);

            var slipZip = Path.Combine(root, "slip.zip");
            using (var archive = ZipFile.Open(slipZip, ZipArchiveMode.Create))
            {
                WriteEntry(archive, "manifest.json", """
                    { "schemaVersion": 1, "id": "evil", "name": "Evil", "version": "1.0.0", "entry": "plugin.lua" }
                    """);
                WriteEntry(archive, "../escaped.txt", "boom");
                WriteEntry(archive, "plugin.lua", "return { render = function() return {} end }");
            }
            Assert.Throws<InvalidDataException>(() => store.ImportPackage(slipZip));

            store.Uninstall("hello-hud");
            Assert.Empty(store.Discover().Plugins);
        }
        finally
        {
            try { Directory.Delete(root, recursive: true); } catch { }
        }
    }

    [Fact]
    public async Task Runtime_enforces_sandbox_budget_permission_approval_allowlists_and_secret_isolation()
    {
        var root = CreateTempRoot("nebula-ext-rt-");
        try
        {
            var store = new WindowsExternalPluginStore(root);
            var srcDir = Path.Combine(root, "src-plugin");
            Directory.CreateDirectory(srcDir);
            File.WriteAllText(Path.Combine(srcDir, "manifest.json"), """
                {
                  "schemaVersion": 1,
                  "id": "sandbox-check",
                  "name": "Sandbox Check",
                  "version": "1.0.0",
                  "entry": "plugin.lua",
                  "permissions": {
                    "https": ["https://allowed.example.com/v1/data"],
                    "cli": [{ "id": "probe", "executable": "probe", "allowedArgs": [["status", "--json"]] }]
                  },
                  "settings": [
                    { "key": "api_key", "type": "Secret", "label": "Secret Key", "default": "" }
                  ]
                }
                """, Encoding.UTF8);

            // Script verifies globals are stripped, unpermitted URLs/CLI args are blocked,
            // plaintext secret is hidden from ctx.settings, and permitted HTTPS injects header in C#.
            File.WriteAllText(Path.Combine(srcDir, "plugin.lua"), """
                local M = {}
                function M.render(ctx)
                  local leaked_globals = (os ~= nil) or (io ~= nil) or (load ~= nil) or (require ~= nil) or (ctx.settings.api_key ~= nil)
                  local blocked_http = ctx.http_get("https://evil.example.com/steal")
                  local blocked_cli = ctx.cli_run("probe", { "delete-all" })
                  local allowed_http = ctx.http_get("https://allowed.example.com/v1/data", {
                    Authorization = "Bearer {{secret:api_key}}"
                  })
                  local allowed_cli = ctx.cli_run("probe", { "status", "--json" })
                  return {
                    title = ctx.title,
                    sections = {
                      {
                        label = "SANDBOX",
                        primary = leaked_globals and "LEAKED" or "CLEAN",
                        secondary = tostring(blocked_http.ok) .. "|" .. tostring(blocked_cli.ok) .. "|" .. tostring(allowed_http.ok) .. "|" .. tostring(allowed_cli.ok)
                      }
                    },
                    footer = "ok"
                  }
                end
                return M
                """, Encoding.UTF8);

            var installed = store.ImportPackage(srcDir);
            var secrets = new StubSecretProtector();
            string? capturedAuthHeader = null;
            using var handler = new StubHttpHandler(req =>
            {
                capturedAuthHeader = req.Headers.Authorization?.ToString();
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent("""{"ok":true}""", Encoding.UTF8, "application/json")
                };
            });
            using var runtime = new LuaExternalPluginRuntime(
                secrets,
                httpHandler: handler,
                commandRunner: (_, _, _) => Task.FromResult(new CliCommandResult(0, """{"ok":true}""", "")),
                executableResolver: (_, _) => @"C:\Fake\probe.exe");

            // 1. Unapproved permission fingerprint must block execution before running Lua.
            var unapproved = new ExternalPluginInstanceState
            {
                PluginId = installed.Manifest.Id,
                IsVisible = true,
                ApprovedPermissionFingerprint = "outdated-fingerprint"
            };
            var denied = await runtime.ExecuteAsync(installed, unapproved);
            Assert.NotNull(denied.Error);
            Assert.Contains("权限", denied.Error);
            Assert.Empty(handler.Requests);

            // 2. Approved execution: secret is substituted in C#, never exposed to Lua.
            var approved = new ExternalPluginInstanceState
            {
                PluginId = installed.Manifest.Id,
                IsVisible = true,
                ApprovedPermissionFingerprint = installed.PermissionFingerprint,
                ProtectedSecrets = new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    ["api_key"] = secrets.Protect("sk-super-secret-value")
                }
            };
            var display = await runtime.ExecuteAsync(installed, approved);
            Assert.Null(display.Error);
            Assert.Single(display.Sections);
            Assert.Equal("CLEAN", display.Sections[0].Primary);
            Assert.Equal("false|false|true|true", display.Sections[0].Secondary);
            Assert.Equal("Bearer sk-super-secret-value", capturedAuthHeader);
            Assert.Single(handler.Requests);

            // 3. Hot-reload: overwrite plugin.lua on disk with a new string and execute again (no reinstall!).
            File.WriteAllText(installed.EntryScriptPath, """
                return {
                  render = function(ctx)
                    return { title = ctx.title, sections = { { label = "HOT", primary = "RELOADED-V2" } }, footer = "hot" }
                  end
                }
                """, Encoding.UTF8);
            var hot = await runtime.ExecuteAsync(installed, approved);
            Assert.Equal("RELOADED-V2", hot.Sections[0].Primary);

            // 4. Infinite loop exceeds instruction budget cleanly without hanging.
            File.WriteAllText(installed.EntryScriptPath, "return { render = function() while true do end end }", Encoding.UTF8);
            var looped = await runtime.ExecuteAsync(installed, approved);
            Assert.NotNull(looped.Error);
            Assert.Contains("预算", looped.Error);
        }
        finally
        {
            try { Directory.Delete(root, recursive: true); } catch { }
        }
    }

    [Fact]
    public async Task Packaged_ai_usage_external_plugin_parses_real_agy_165_and_deepseek_payloads()
    {
        var pluginSourceDir = Path.Combine(RepoRoot, "plugins", "ai-usage");
        var root = CreateTempRoot("nebula-ext-ai-");
        try
        {
            var store = new WindowsExternalPluginStore(root);
            var installed = store.ImportPackage(pluginSourceDir);
            Assert.Equal("ai-usage", installed.Manifest.Id);
            Assert.Equal("AiUsage", installed.Manifest.ReplacesBuiltInKind);

            var secrets = new StubSecretProtector();
            var agyJson = """
                {
                  "conversation_id": "",
                  "status": "SUCCESS",
                  "command": {
                    "name": "usage",
                    "data": {
                      "groups": [
                        {
                          "name": "Gemini Models",
                          "buckets": [
                            { "id": "gemini-weekly", "window": "weekly", "remaining_fraction": 0.698, "reset_time": "2026-12-30T11:12:47Z" },
                            { "id": "gemini-5h", "window": "5h", "remaining_fraction": 0.526, "reset_time": "2026-12-29T15:33:44Z" }
                          ]
                        },
                        {
                          "name": "Claude and GPT models",
                          "buckets": [
                            { "id": "3p-weekly", "window": "weekly", "remaining_fraction": 0, "reset_time": "2026-12-29T14:24:45Z" },
                            { "id": "3p-5h", "window": "5h", "disabled": true, "remaining_fraction": 1 }
                          ]
                        }
                      ]
                    }
                  }
                }
                """;
            var deepSeekJson = """
                {
                  "is_available": true,
                  "balance_infos": [
                    { "currency": "USD", "total_balance": "1.50", "granted_balance": "0.00", "topped_up_balance": "1.50" },
                    { "currency": "CNY", "total_balance": "48.50", "granted_balance": "8.50", "topped_up_balance": "40.00" }
                  ]
                }
                """;

            using var handler = new StubHttpHandler(req =>
            {
                Assert.Equal("https://api.deepseek.com/user/balance", req.RequestUri!.AbsoluteUri);
                Assert.Equal("Bearer sk-deepseek-test", req.Headers.Authorization?.ToString());
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(deepSeekJson, Encoding.UTF8, "application/json")
                };
            });

            var fixedNow = new DateTimeOffset(2026, 12, 29, 12, 0, 0, TimeSpan.Zero);
            using var runtime = new LuaExternalPluginRuntime(
                secrets,
                httpHandler: handler,
                commandRunner: (_, args, _) =>
                {
                    Assert.Equal(["usage", "--json"], args);
                    return Task.FromResult(new CliCommandResult(0, agyJson, ""));
                },
                executableResolver: (_, _) => @"C:\Local\agy\bin\agy.exe",
                timeProvider: new FixedTimeProvider(fixedNow));

            var state = ExternalPluginController.CreateDefaultState(installed, isVisible: true, approved: true) with
            {
                ProtectedSecrets = new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    ["deepseek_api_key"] = secrets.Protect("sk-deepseek-test")
                }
            };

            // With DeepSeek API key configured: two Gemini progress bars (5h + weekly) + DeepSeek balance.
            var display = await runtime.ExecuteAsync(installed, state);
            Assert.Null(display.Error);
            Assert.Equal(3, display.Sections.Count);

            var gemini5h = display.Sections[0];
            Assert.Equal("GEMINI · 5H 额度", gemini5h.Label);
            Assert.Equal("53%", gemini5h.Primary);
            Assert.Equal("3h 34m 后重置", gemini5h.Badge);
            Assert.NotNull(gemini5h.Progress);
            Assert.InRange(gemini5h.Progress!.Value, 0.52, 0.53);
            Assert.False(gemini5h.Warning);

            var geminiWeekly = display.Sections[1];
            Assert.Equal("GEMINI · 周额度", geminiWeekly.Label);
            Assert.Equal("70%", geminiWeekly.Primary);
            Assert.Equal("23h 13m 后重置", geminiWeekly.Badge);
            Assert.NotNull(geminiWeekly.Progress);
            Assert.InRange(geminiWeekly.Progress!.Value, 0.69, 0.70);
            Assert.False(geminiWeekly.Warning);

            var deepSeek = display.Sections[2];
            Assert.Equal("DEEPSEEK", deepSeek.Label);
            Assert.Equal("¥48.50", deepSeek.Primary);
            Assert.Contains("赠送 ¥8.50", deepSeek.Secondary);
            Assert.Contains("充值 ¥40.00", deepSeek.Secondary);
            Assert.Equal("可用", deepSeek.Badge);
            Assert.False(deepSeek.Warning);

            // Without DeepSeek API key configured: hide DeepSeek completely, leaving only the two Gemini bars.
            var noDeepSeekState = ExternalPluginController.CreateDefaultState(installed, isVisible: true, approved: true);
            var noDeepSeekDisplay = await runtime.ExecuteAsync(installed, noDeepSeekState);
            Assert.Null(noDeepSeekDisplay.Error);
            Assert.Equal(2, noDeepSeekDisplay.Sections.Count);
            Assert.Equal("GEMINI · 5H 额度", noDeepSeekDisplay.Sections[0].Label);
            Assert.Equal("GEMINI · 周额度", noDeepSeekDisplay.Sections[1].Label);
            Assert.DoesNotContain(noDeepSeekDisplay.Sections, s => s.Label.Contains("DEEPSEEK", StringComparison.OrdinalIgnoreCase));
        }
        finally
        {
            try { Directory.Delete(root, recursive: true); } catch { }
        }
    }

    [Fact]
    public async Task Controller_manages_import_permission_approval_replacement_and_uninstall()
    {
        var pluginSourceDir = Path.Combine(RepoRoot, "plugins", "ai-usage");
        var root = CreateTempRoot("nebula-ext-ctrl-");
        try
        {
            var store = new WindowsExternalPluginStore(root);
            IReadOnlyList<ExternalPluginInstanceState> saved = [];
            var controller = new ExternalPluginController(store, [], states =>
            {
                saved = states;
                return Task.CompletedTask;
            });

            Assert.Empty(controller.Installed);
            Assert.False(controller.HasEnabledPlugins);
            Assert.False(controller.ReplacesBuiltIn("AiUsage"));

            // Drop directly into plugins dir and rescan (zero reinstall!).
            store.ImportPackage(pluginSourceDir);
            controller.ReloadFromDisk();
            Assert.Single(controller.Installed);
            Assert.True(controller.ReplacesBuiltIn("AiUsage"));
            Assert.True(controller.RequiresPermissionApproval("ai-usage"));

            // Attempting to enable without explicit permission approval fails safely.
            Assert.False(await controller.SetEnabledAsync("ai-usage", enabled: true, approvePermissions: false));
            Assert.False(controller.HasEnabledPlugins);

            // Enabling with approval succeeds and persists.
            Assert.True(await controller.SetEnabledAsync("ai-usage", enabled: true, approvePermissions: true));
            Assert.True(controller.HasEnabledPlugins);
            Assert.False(controller.RequiresPermissionApproval("ai-usage"));
            Assert.Single(saved);

            // Uninstall removes both disk files and persisted state.
            Assert.True(await controller.UninstallAsync("ai-usage"));
            Assert.Empty(controller.Installed);
            Assert.Empty(saved);
            Assert.False(controller.HasEnabledPlugins);
        }
        finally
        {
            try { Directory.Delete(root, recursive: true); } catch { }
        }
    }

    private static void WriteEntry(ZipArchive archive, string path, string content)
    {
        using var writer = new StreamWriter(archive.CreateEntry(path).Open(), Encoding.UTF8);
        writer.Write(content);
    }
}

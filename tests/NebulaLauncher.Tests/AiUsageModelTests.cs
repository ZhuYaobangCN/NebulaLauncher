using System.Text.Json;
using NebulaLauncher.Application.Widgets;
using NebulaLauncher.Core.Models;
using NebulaLauncher.Infrastructure.Windows.Persistence;
using NebulaLauncher.Infrastructure.Windows.Widgets;

namespace NebulaLauncher.Tests;

public sealed class AiUsageModelTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 24, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public void DeepSeekParserReadsCnyUsdMultiCurrencyAndUnavailableStates()
    {
        var cny = AiUsageJsonParser.ParseDeepSeekBalance("""
            {
              "is_available": true,
              "balance_infos": [
                { "currency": "USD", "total_balance": "0.00", "granted_balance": "0.00", "topped_up_balance": "0.00" },
                { "currency": "CNY", "total_balance": "110.50", "granted_balance": "10.50", "topped_up_balance": "100.00" }
              ]
            }
            """);
        Assert.Equal(AiProviderState.Available, cny.State);
        Assert.True(cny.IsAvailable);
        Assert.Equal("CNY", cny.Currency);
        Assert.Equal(110.50m, cny.TotalBalance);
        Assert.Equal(10.50m, cny.GrantedBalance);
        Assert.Equal(100.00m, cny.ToppedUpBalance);

        var usd = AiUsageJsonParser.ParseDeepSeekBalance("""
            {
              "is_available": false,
              "balance_infos": [
                { "currency": "USD", "total_balance": "0.00", "granted_balance": "0.00", "topped_up_balance": "0.00" }
              ]
            }
            """);
        Assert.Equal(AiProviderState.Available, usd.State);
        Assert.False(usd.IsAvailable);
        Assert.Equal("USD", usd.Currency);
        Assert.Equal(0m, usd.TotalBalance);

        var empty = AiUsageJsonParser.ParseDeepSeekBalance("""{"is_available":false,"balance_infos":[]}""");
        Assert.Equal(AiProviderState.Available, empty.State);
        Assert.Null(empty.TotalBalance);
        Assert.Null(empty.Currency);
    }

    [Theory]
    [InlineData("")]
    [InlineData("[]")]
    [InlineData("{}")]
    [InlineData("""{"is_available":true}""")]
    [InlineData("""{"is_available":true,"balance_infos":[{"currency":"CNY"}]}""")]
    [InlineData("""{"is_available":true,"balance_infos":[{"currency":"","total_balance":"1.00"}]}""")]
    public void DeepSeekParserRejectsMalformedPayloads(string payload)
    {
        Assert.ThrowsAny<Exception>(() => AiUsageJsonParser.ParseDeepSeekBalance(payload));
    }

    [Fact]
    public void AgyParserReadsCommandResultEnvelopeAndSelectsGeminiGroup()
    {
        var json = """
            {
              "command_result": {
                "status": "success",
                "data": {
                  "plan": "Google AI Pro",
                  "credits": { "balance": 42, "use_g1_credits": true },
                  "groups": [
                    {
                      "id": "third-party-group",
                      "description": "Claude & GPT",
                      "buckets": [
                        { "id": "5-hour-limit", "remaining_fraction": 0.10, "reset_time": "2026-12-24T13:00:00Z" }
                      ]
                    },
                    {
                      "id": "gemini-model-group",
                      "description": "Gemini Models (Flash & Pro)",
                      "buckets": [
                        { "id": "5-hour-limit", "remaining_fraction": 0.82, "reset_time": "2026-12-24T15:20:00Z" },
                        { "id": "weekly-limit", "remaining_fraction": 0.64, "reset_time": "2026-12-28T14:32:00Z" }
                      ]
                    }
                  ]
                }
              }
            }
            """;
        var parsed = AiUsageJsonParser.ParseAgyUsage(json);
        Assert.Equal(AiProviderState.Available, parsed.State);
        Assert.Equal("Google AI Pro", parsed.Plan);
        Assert.Equal(0.82, parsed.ShortWindowRemainingFraction);
        Assert.Equal(new DateTimeOffset(2026, 12, 24, 15, 20, 0, TimeSpan.Zero), parsed.ShortWindowResetUtc);
        Assert.Equal(0.64, parsed.WeeklyRemainingFraction);
        Assert.Equal(new DateTimeOffset(2026, 12, 28, 14, 32, 0, TimeSpan.Zero), parsed.WeeklyResetUtc);
        Assert.Equal(42, parsed.CreditsBalance);
        Assert.Null(parsed.Error);
    }

    [Fact]
    public void AgyParserHandlesCamelCaseNdjsonEpochSentinelAndErrorStatus()
    {
        var ndjson = "warning: checking cache\n" +
            """{"planName":"Google AI Ultra","creditsBalance":12.5,"modelGroups":[{"modelGroup":"Gemini","buckets":[{"name":"session","remainingFraction":1.0,"resetAt":"1970-01-01T00:00:00Z"}]}]}""";
        var parsed = AiUsageJsonParser.ParseAgyUsage(ndjson);
        Assert.Equal(AiProviderState.Available, parsed.State);
        Assert.Equal("Google AI Ultra", parsed.Plan);
        Assert.Equal(1.0, parsed.ShortWindowRemainingFraction);
        Assert.Null(parsed.ShortWindowResetUtc);
        Assert.Equal(12.5, parsed.CreditsBalance);

        var failed = AiUsageJsonParser.ParseAgyUsage("""{"command_result":{"status":"error","error":"Not logged in"}}""");
        Assert.Equal(AiProviderState.Error, failed.State);
        Assert.Contains("Not logged in", failed.Error);

        Assert.Throws<InvalidDataException>(() => AiUsageJsonParser.ParseAgyUsage("plain text without json"));
        Assert.Throws<InvalidDataException>(() => AiUsageJsonParser.ParseAgyUsage("""{"command_result":{"status":"success","data":{}}}"""));
    }

    [Fact]
    public void LuaFormatsAvailableWarningDisabledUnconfiguredAndErrorStates()
    {
        var engine = new LuaWidgetScriptEngine();
        var healthy = new AiUsageSnapshot(
            new(AiProviderState.Available, "Google AI Pro", 0.82, Now.AddHours(3).AddMinutes(20), 0.64, Now.AddDays(4), 42, null),
            new(AiProviderState.Available, true, "CNY", 110.50m, 10.50m, 100.00m, null),
            Now.AddMinutes(-5));
        var display = engine.RenderAiUsage(healthy, Now);
        Assert.Equal("82%", display.GeminiPrimary);
        Assert.Equal("周 64% · 积分 42", display.GeminiSecondary);
        Assert.Equal("3h 20m 后重置", display.GeminiReset);
        Assert.Equal(0.82, display.GeminiProgress, 3);
        Assert.False(display.GeminiWarning);
        Assert.Equal("¥110.50", display.DeepSeekPrimary);
        Assert.Equal("充值 ¥100.00 · 赠送 ¥10.50", display.DeepSeekDetail);
        Assert.Equal("可用", display.DeepSeekStatus);
        Assert.False(display.DeepSeekWarning);
        Assert.Equal("5 分钟前更新", display.UpdatedText);

        var warning = new AiUsageSnapshot(
            new(AiProviderState.Available, "Pro", 0.12, Now.AddSeconds(35), 0.50, null, null, null),
            new(AiProviderState.Available, false, "USD", 2.50m, 0m, 2.50m, null),
            Now);
        var warnDisplay = engine.RenderAiUsage(warning, Now);
        Assert.True(warnDisplay.GeminiWarning);
        Assert.Equal("即将重置", warnDisplay.GeminiReset);
        Assert.True(warnDisplay.DeepSeekWarning);
        Assert.Equal("$2.50", warnDisplay.DeepSeekPrimary);
        Assert.Equal("余额不足", warnDisplay.DeepSeekStatus);
        Assert.Equal("刚刚更新", warnDisplay.UpdatedText);

        var disabled = engine.RenderAiUsage(new(
            new(AiProviderState.Disabled, null, null, null, null, null, null, null),
            DeepSeekBalanceSnapshot.Empty, null), Now);
        Assert.Equal("已关闭", disabled.GeminiPrimary);
        Assert.Equal("未配置", disabled.DeepSeekPrimary);
        Assert.Equal("等待查询", disabled.UpdatedText);

        var errored = engine.RenderAiUsage(new(
            new(AiProviderState.Error, null, null, null, null, null, null, "未找到 agy"),
            new(AiProviderState.Error, null, null, null, null, null, "API 密钥无效"), Now.AddHours(-2)), Now);
        Assert.Equal("—", errored.GeminiPrimary);
        Assert.Equal("未找到 agy", errored.GeminiSecondary);
        Assert.True(errored.GeminiWarning);
        Assert.Equal("—", errored.DeepSeekPrimary);
        Assert.Equal("API 密钥无效", errored.DeepSeekDetail);
        Assert.True(errored.DeepSeekWarning);
        Assert.Equal("2 小时前更新", errored.UpdatedText);
    }

    [Fact]
    public void LuaRejectsMalformedOutputAndInstructionBudgetOverrunForAiUsage()
    {
        var badProgress = new LuaWidgetScriptEngine(new Dictionary<DesktopWidgetKind, string>
        {
            [DesktopWidgetKind.AiUsage] = "return { render=function() return {gemini_primary='1',gemini_secondary='',gemini_reset='',gemini_progress=2,gemini_warning=false,deepseek_primary='1',deepseek_detail='',deepseek_status='',deepseek_warning=false,updated=''} end }"
        });
        Assert.Throws<InvalidDataException>(() => badProgress.RenderAiUsage(AiUsageSnapshot.Empty, Now));

        var endless = new LuaWidgetScriptEngine(new Dictionary<DesktopWidgetKind, string>
        {
            [DesktopWidgetKind.AiUsage] = "return { render=function() while true do end end }"
        });
        Assert.Throws<InvalidDataException>(() => endless.RenderAiUsage(AiUsageSnapshot.Empty, Now));
    }

    [Fact]
    public async Task AiUsageModuleUsesDesktopLayerPersistsSettingsAndPreservesUnknownJson()
    {
        var timer = new DesktopWidget { Id = "timer", Kind = DesktopWidgetKind.Timer, EndsAtUtc = Now.AddMinutes(5) };
        var controller = new DesktopWidgetController([timer], _ => Task.CompletedTask, new LuaWidgetScriptEngine());
        Assert.True(await controller.SetKindEnabledAsync(DesktopWidgetKind.AiUsage, true));
        var item = controller.ModuleItem(DesktopWidgetKind.AiUsage)!;
        Assert.Equal("AI 额度", item.Title);
        Assert.NotNull(item.AiUsage);
        Assert.Equal(15, item.AiUsage!.RefreshIntervalMinutes);
        Assert.Equal(new WidgetWindowPresentation(WidgetWindowLayer.Desktop, false, false), WidgetWindowPolicy.ForKind(item.Kind));

        using var ext = JsonDocument.Parse("""{"keep":true}""");
        var updated = item with
        {
            Title = "模型配额",
            AiUsage = item.AiUsage with
            {
                RefreshIntervalMinutes = 30,
                AgyPath = @"C:\Tools\agy.exe",
                ProtectedDeepSeekApiKey = "enc:abc",
                AdditionalData = new() { ["future"] = ext.RootElement.Clone() }
            }
        };
        Assert.True(await controller.UpdateAsync(updated));
        var roundTrip = JsonSerializer.Deserialize<DesktopWidget>(JsonSerializer.Serialize(controller.ModuleItem(DesktopWidgetKind.AiUsage)!))!;
        Assert.Equal("模型配额", roundTrip.Title);
        Assert.Equal(30, roundTrip.AiUsage!.RefreshIntervalMinutes);
        Assert.Equal(@"C:\Tools\agy.exe", roundTrip.AiUsage.AgyPath);
        Assert.Equal("enc:abc", roundTrip.AiUsage.ProtectedDeepSeekApiKey);
        Assert.True(roundTrip.AiUsage.AdditionalData!["future"].GetProperty("keep").GetBoolean());
        Assert.Equal(timer, controller.Items.Single(w => w.Id == timer.Id));

        Assert.False(await controller.UpdateAsync(updated with { AiUsage = updated.AiUsage with { RefreshIntervalMinutes = 0 } }));
        Assert.False(await controller.UpdateAsync(updated with { AiUsage = updated.AiUsage with { AgyPath = "bad\npath" } }));
        Assert.Equal(0, (int)DesktopWidgetKind.Timer);
        Assert.Equal(1, (int)DesktopWidgetKind.Date);
        Assert.Equal(2, (int)DesktopWidgetKind.SystemStatus);
        Assert.Equal(3, (int)DesktopWidgetKind.AudioSpectrum);
        Assert.Equal(4, (int)DesktopWidgetKind.AiUsage);
    }

    [Fact]
    public void OptionalAiUsageHotkeyRoundTripsAndPreservesUnknownSettingsAndUnlockReservation()
    {
        var settings = JsonSerializer.Deserialize<LauncherSettings>("""{"future":{"retained":true},"ScreenLockEnabled":false}""")!;
        Assert.Null(settings.AiUsageWidgetHotkey);
        var key = new HotkeyGesture(HotkeyModifiers.Control | HotkeyModifiers.Alt, 0x7B);
        var assigned = ShortcutConfiguration.From(settings) with { AiUsageWidget = key };
        assigned.Validate();
        var saved = assigned.Patch(settings);
        var roundTrip = JsonSerializer.Deserialize<LauncherSettings>(JsonSerializer.Serialize(saved))!;
        Assert.Equal(key, roundTrip.AiUsageWidgetHotkey);
        Assert.True(roundTrip.AdditionalData!["future"].GetProperty("retained").GetBoolean());
        Assert.False(roundTrip.ScreenLockEnabled);
        Assert.Throws<ArgumentException>(() => (assigned with { TimerWidget = key }).Validate());
        Assert.Throws<ArgumentException>(() => (assigned with { AiUsageWidget = assigned.ScreenLock, ScreenLockHotkeyEnabled = false }).Validate());
        Assert.Null((assigned with { AiUsageWidget = null }).Patch(roundTrip).AiUsageWidgetHotkey);
    }

    [Fact]
    public async Task SqliteSchemaOneRoundTripsAiUsageWidgetProtectedKeyAndNestedUnknownJson()
    {
        var root = Path.Combine(Environment.GetEnvironmentVariable("NEBULA_TEST_ROOT") ?? Path.GetTempPath(),
            "ai-usage-sqlite-" + Guid.NewGuid().ToString("N"));
        try
        {
            var store = new SqliteLauncherStore(Path.Combine(root, "launcher.db"));
            await store.InitializeAsync();
            using var extension = JsonDocument.Parse("""{"futureFlag":true}""");
            var widget = new DesktopWidget
            {
                Id = "widget:ai",
                Kind = DesktopWidgetKind.AiUsage,
                Title = "AI 额度",
                Left = 240,
                Top = 320,
                Scale = 1.2,
                AiUsage = new AiUsageWidgetSettings
                {
                    RefreshIntervalMinutes = 20,
                    GeminiEnabled = true,
                    AgyPath = @"C:\Tools\agy.exe",
                    DeepSeekEnabled = true,
                    ProtectedDeepSeekApiKey = "enc:opaque-dpapi-blob",
                    AdditionalData = new() { ["future"] = extension.RootElement.Clone() }
                }
            };
            var key = new HotkeyGesture(HotkeyModifiers.Control | HotkeyModifiers.Alt, 0x7A);
            await store.SaveSettingsAsync(new LauncherSettings { Widgets = [widget], AiUsageWidgetHotkey = key });

            var loaded = await store.LoadSettingsAsync();
            Assert.NotNull(loaded);
            Assert.Equal(key, loaded!.AiUsageWidgetHotkey);
            var reloaded = Assert.Single(loaded.Widgets);
            Assert.Equal(DesktopWidgetKind.AiUsage, reloaded.Kind);
            Assert.Equal("AI 额度", reloaded.Title);
            Assert.Equal(20, reloaded.AiUsage!.RefreshIntervalMinutes);
            Assert.Equal(@"C:\Tools\agy.exe", reloaded.AiUsage.AgyPath);
            Assert.Equal("enc:opaque-dpapi-blob", reloaded.AiUsage.ProtectedDeepSeekApiKey);
            Assert.True(reloaded.AiUsage.AdditionalData!["future"].GetProperty("futureFlag").GetBoolean());
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, true);
        }
    }
}

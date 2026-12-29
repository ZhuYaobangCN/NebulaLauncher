using System.Globalization;
using System.Text.Json;

namespace NebulaLauncher.Application.Widgets;

/// <summary>Parses documented DeepSeek balance and Antigravity CLI usage JSON payloads without external I/O.</summary>
public static class AiUsageJsonParser
{
    public static DeepSeekBalanceSnapshot ParseDeepSeekBalance(string json)
    {
        if (string.IsNullOrWhiteSpace(json)) throw new InvalidDataException("DeepSeek 返回内容为空。");
        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;
        if (root.ValueKind != JsonValueKind.Object) throw new InvalidDataException("DeepSeek 余额响应不是 JSON 对象。");
        if (!root.TryGetProperty("is_available", out var availableElement) ||
            availableElement.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
            throw new InvalidDataException("DeepSeek 余额响应缺少可用状态。");
        var isAvailable = availableElement.GetBoolean();
        if (!root.TryGetProperty("balance_infos", out var infosElement) || infosElement.ValueKind != JsonValueKind.Array)
            throw new InvalidDataException("DeepSeek 余额响应缺少余额明细。");
        var entries = new List<(string Currency, decimal Total, decimal Granted, decimal ToppedUp)>();
        foreach (var entry in infosElement.EnumerateArray())
        {
            if (entry.ValueKind != JsonValueKind.Object) throw new InvalidDataException("DeepSeek 余额明细项格式无效。");
            var currency = ReadString(entry, "currency")?.Trim().ToUpperInvariant();
            if (string.IsNullOrEmpty(currency)) throw new InvalidDataException("DeepSeek 余额明细缺少币种。");
            var total = ReadRequiredDecimal(entry, "total_balance");
            var granted = ReadOptionalDecimal(entry, "granted_balance") ?? 0m;
            var toppedUp = ReadOptionalDecimal(entry, "topped_up_balance") ?? 0m;
            entries.Add((currency, total, granted, toppedUp));
        }
        if (entries.Count == 0)
            return new(AiProviderState.Available, isAvailable, null, null, null, null, null);
        var chosen = entries.FirstOrDefault(item => item.Currency == "CNY" && item.Total > 0m);
        if (string.IsNullOrEmpty(chosen.Currency))
            chosen = entries.FirstOrDefault(item => item.Total > 0m);
        if (string.IsNullOrEmpty(chosen.Currency))
            chosen = entries.FirstOrDefault(item => item.Currency == "CNY");
        if (string.IsNullOrEmpty(chosen.Currency))
            chosen = entries[0];
        return new(AiProviderState.Available, isAvailable, chosen.Currency, chosen.Total, chosen.Granted, chosen.ToppedUp, null);
    }

    public static GeminiQuotaSnapshot ParseAgyUsage(string output)
    {
        if (string.IsNullOrWhiteSpace(output)) throw new InvalidDataException("agy 未返回配额数据。");
        using var document = ParseJsonPayload(output);
        var root = document.RootElement;
        if (root.ValueKind != JsonValueKind.Object) throw new InvalidDataException("agy 返回内容不是 JSON 对象。");
        var payload = root;
        if (TryGetObject(root, out var commandObject, "command", "command_result", "commandResult"))
        {
            var status = ReadString(commandObject, "status") ?? ReadString(root, "status");
            if (status is not null && !status.Equals("success", StringComparison.OrdinalIgnoreCase) &&
                !status.Equals("ok", StringComparison.OrdinalIgnoreCase))
            {
                var message = ReadString(commandObject, "error", "message") ?? ReadString(root, "error", "message") ?? "agy 配额查询返回失败状态。";
                return new(AiProviderState.Error, null, null, null, null, null, null, SanitizeText(message, 120));
            }
            if (TryGetObject(commandObject, out var innerData, "data")) payload = innerData;
            else payload = commandObject;
        }
        else if (TryGetObject(root, out var topData, "data"))
        {
            var status = ReadString(root, "status");
            if (status is not null && !status.Equals("success", StringComparison.OrdinalIgnoreCase) &&
                !status.Equals("ok", StringComparison.OrdinalIgnoreCase))
            {
                var message = ReadString(root, "error", "message") ?? "agy 配额查询返回失败状态。";
                return new(AiProviderState.Error, null, null, null, null, null, null, SanitizeText(message, 120));
            }
            payload = topData;
        }
        else if (ReadString(root, "status") is { } rootStatus &&
            !rootStatus.Equals("success", StringComparison.OrdinalIgnoreCase) &&
            !rootStatus.Equals("ok", StringComparison.OrdinalIgnoreCase))
        {
            var message = ReadString(root, "error", "message") ?? "agy 配额查询返回失败状态。";
            return new(AiProviderState.Error, null, null, null, null, null, null, SanitizeText(message, 120));
        }

        var plan = SanitizeOptional(ReadString(payload, "plan", "plan_name", "planName", "tier"), 48);
        double? credits = null;
        if (TryGetObject(payload, out var creditsObject, "credits", "ai_credits", "aiCredits"))
            credits = ReadOptionalDouble(creditsObject, "balance", "remaining", "amount");
        else
            credits = ReadOptionalDouble(payload, "credits_balance", "creditsBalance");
        if (credits is { } c && (!double.IsFinite(c) || c < 0)) credits = null;

        double? shortFraction = null; DateTimeOffset? shortReset = null;
        double? weeklyFraction = null; DateTimeOffset? weeklyReset = null;
        if (TryGetArray(payload, out var groups, "groups", "model_groups", "modelGroups", "pools"))
        {
            var groupObjects = groups.EnumerateArray().Where(element => element.ValueKind == JsonValueKind.Object).ToArray();
            if (groupObjects.Length > 0)
            {
                var selected = groupObjects.FirstOrDefault(IsGeminiGroup);
                if (selected.ValueKind != JsonValueKind.Object) selected = groupObjects[0];
                ExtractBuckets(selected, ref shortFraction, ref shortReset, ref weeklyFraction, ref weeklyReset);
            }
        }
        else
        {
            ExtractBuckets(payload, ref shortFraction, ref shortReset, ref weeklyFraction, ref weeklyReset);
        }

        if (plan is null && credits is null && shortFraction is null && weeklyFraction is null)
            throw new InvalidDataException("agy 返回数据缺少配额字段。");
        return new(AiProviderState.Available, plan, shortFraction, shortReset, weeklyFraction, weeklyReset, credits, null);
    }

    private static JsonDocument ParseJsonPayload(string output)
    {
        var trimmed = output.Trim();
        try { return JsonDocument.Parse(trimmed); }
        catch (JsonException) { }
        // Support stream-json / NDJSON or diagnostic lines before the final JSON envelope.
        var lines = trimmed.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries);
        for (var index = lines.Length - 1; index >= 0; index--)
        {
            var candidate = lines[index].Trim();
            if (!candidate.StartsWith('{') || !candidate.EndsWith('}')) continue;
            try
            {
                var doc = JsonDocument.Parse(candidate);
                var root = doc.RootElement;
                if (root.ValueKind == JsonValueKind.Object &&
                    (HasAnyProperty(root, "command", "command_result", "commandResult", "groups", "model_groups", "modelGroups", "buckets", "plan", "data")))
                    return doc;
                doc.Dispose();
            }
            catch (JsonException) { }
        }
        throw new InvalidDataException("无法解析 agy 输出的 JSON 数据。");
    }

    private static bool IsGeminiGroup(JsonElement group)
    {
        foreach (var name in new[] { "id", "name", "model_group", "modelGroup", "description", "label" })
        {
            if (ReadString(group, name) is { } text && text.Contains("gemini", StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }

    private static void ExtractBuckets(JsonElement container, ref double? shortFraction, ref DateTimeOffset? shortReset,
        ref double? weeklyFraction, ref DateTimeOffset? weeklyReset)
    {
        if (TryGetArray(container, out var buckets, "buckets", "windows", "limits"))
        {
            foreach (var bucket in buckets.EnumerateArray())
            {
                if (bucket.ValueKind != JsonValueKind.Object) continue;
                if (bucket.TryGetProperty("disabled", out var disabledElement) && disabledElement.ValueKind == JsonValueKind.True)
                    continue;
                var fraction = ReadFraction(bucket);
                var reset = ReadResetTime(bucket);
                var label = (ReadString(bucket, "window", "id", "name", "period", "type") ?? "").ToLowerInvariant();
                if (label.Contains("week") || label.Contains("7d"))
                {
                    weeklyFraction ??= fraction;
                    weeklyReset ??= reset;
                }
                else if (shortFraction is null)
                {
                    shortFraction = fraction;
                    shortReset = reset;
                }
                else if (weeklyFraction is null)
                {
                    weeklyFraction = fraction;
                    weeklyReset = reset;
                }
            }
        }
        if (shortFraction is null && weeklyFraction is null)
        {
            shortFraction = ReadFraction(container);
            shortReset = ReadResetTime(container);
        }
    }

    private static double? ReadFraction(JsonElement element)
    {
        if (ReadOptionalDouble(element, "remaining_fraction", "remainingFraction") is { } fraction &&
            double.IsFinite(fraction) && fraction is >= 0 and <= 1)
            return fraction;
        if (ReadOptionalDouble(element, "remaining_percent", "remainingPercent", "remaining_percentage", "remainingPercentage") is { } percent &&
            double.IsFinite(percent) && percent is >= 0 and <= 100)
            return percent / 100d;
        return null;
    }

    private static DateTimeOffset? ReadResetTime(JsonElement element)
    {
        var text = ReadString(element, "reset_time", "resetTime", "reset_at", "resetAt");
        if (string.IsNullOrWhiteSpace(text)) return null;
        if (!DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var parsed))
            return null;
        // Fresh 100% buckets may report Unix epoch 1970-01-01T00:00:00Z before tracking starts.
        return parsed.Year < 2020 ? null : parsed;
    }

    private static bool HasAnyProperty(JsonElement obj, params string[] names) =>
        names.Any(name => obj.TryGetProperty(name, out _));

    private static bool TryGetObject(JsonElement obj, out JsonElement value, params string[] names)
    {
        foreach (var name in names)
            if (obj.TryGetProperty(name, out value) && value.ValueKind == JsonValueKind.Object) return true;
        value = default;
        return false;
    }

    private static bool TryGetArray(JsonElement obj, out JsonElement value, params string[] names)
    {
        foreach (var name in names)
            if (obj.TryGetProperty(name, out value) && value.ValueKind == JsonValueKind.Array) return true;
        value = default;
        return false;
    }

    private static string? ReadString(JsonElement obj, params string[] names)
    {
        foreach (var name in names)
            if (obj.TryGetProperty(name, out var element) && element.ValueKind == JsonValueKind.String)
                return element.GetString();
        return null;
    }

    private static decimal ReadRequiredDecimal(JsonElement obj, string name) =>
        ReadOptionalDecimal(obj, name) ?? throw new InvalidDataException($"DeepSeek 余额字段 {name} 缺失或无效。");

    private static decimal? ReadOptionalDecimal(JsonElement obj, string name)
    {
        if (!obj.TryGetProperty(name, out var element)) return null;
        if (element.ValueKind == JsonValueKind.Number && element.TryGetDecimal(out var numeric)) return numeric;
        if (element.ValueKind == JsonValueKind.String &&
            decimal.TryParse(element.GetString()?.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed))
            return parsed;
        return null;
    }

    private static double? ReadOptionalDouble(JsonElement obj, params string[] names)
    {
        foreach (var name in names)
        {
            if (!obj.TryGetProperty(name, out var element)) continue;
            if (element.ValueKind == JsonValueKind.Number && element.TryGetDouble(out var numeric)) return numeric;
            if (element.ValueKind == JsonValueKind.String &&
                double.TryParse(element.GetString()?.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed))
                return parsed;
        }
        return null;
    }

    private static string? SanitizeOptional(string? value, int maximum)
    {
        var clean = SanitizeText(value, maximum);
        return clean.Length == 0 ? null : clean;
    }

    private static string SanitizeText(string? value, int maximum)
    {
        if (string.IsNullOrWhiteSpace(value)) return "";
        var filtered = new string(value.Trim().Select(ch => char.IsControl(ch) ? ' ' : ch).ToArray()).Trim();
        return filtered.Length <= maximum ? filtered : filtered[..maximum];
    }
}

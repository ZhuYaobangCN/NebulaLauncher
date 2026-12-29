-- Nebula Launcher External Plugin: AI 额度监控 (Gemini + DeepSeek)
-- Hot-reloadable: edit this file and click "重载脚本" or "立即刷新" without reinstalling Nebula Launcher.

local M = {}

local function format_percent(fraction)
  if type(fraction) ~= "number" then return "—" end
  local pct = math.floor(math.max(0, math.min(1, fraction)) * 100 + 0.5)
  return tostring(pct) .. "%"
end

local function format_reset(seconds)
  if type(seconds) ~= "number" or seconds < 0 then return "" end
  if seconds < 60 then return "即将重置" end
  local mins = math.floor(seconds / 60 + 0.5)
  local hours = math.floor(mins / 60)
  local rem_mins = mins % 60
  if hours >= 24 then
    local days = math.floor(hours / 24)
    local rem_hours = hours % 24
    if rem_hours > 0 then
      return string.format("%dd %dh 后重置", days, rem_hours)
    end
    return string.format("%d 天后重置", days)
  end
  if hours > 0 then
    return string.format("%dh %dm 后重置", hours, rem_mins)
  end
  return string.format("%d 分钟后重置", rem_mins)
end

local function format_money(currency, amount)
  if type(amount) ~= "number" then return "—" end
  local symbol = currency == "CNY" and "¥" or (currency == "USD" and "$" or ((currency or "") .. " "))
  return string.format("%s%.2f", symbol, amount)
end

local function read_fraction(bucket)
  if type(bucket) ~= "table" then return nil end
  local f = bucket.remaining_fraction or bucket.remainingFraction or bucket.fraction_remaining or bucket.remaining_ratio
  if type(f) == "number" then
    return math.max(0, math.min(1, f))
  end
  local p = bucket.remaining_percent or bucket.remainingPercentage or bucket.percent_remaining
  if type(p) == "number" then
    return math.max(0, math.min(1, p > 1 and (p / 100) or p))
  end
  local used = bucket.used_fraction or bucket.usedFraction
  if type(used) == "number" then
    return math.max(0, math.min(1, 1 - used))
  end
  return nil
end

local function read_reset_seconds(ctx, bucket)
  if type(bucket) ~= "table" then return nil end
  local direct = bucket.reset_in_seconds or bucket.resetInSeconds
  if type(direct) == "number" and direct >= 0 then return direct end
  local iso = bucket.reset_time or bucket.resetTime or bucket.reset_at or bucket.resetAt or bucket.resets_at
  if type(iso) == "string" and #iso > 0 then
    local target = ctx.parse_iso_unix(iso)
    if type(target) == "number" then
      return math.max(0, target - ctx.now_unix)
    end
  end
  return nil
end

local function is_weekly_bucket(bucket)
  local label = string.lower(tostring(bucket.window or bucket.period or bucket.id or bucket.name or ""))
  return string.find(label, "week", 1, true) ~= nil or string.find(label, "7d", 1, true) ~= nil
end

local function is_short_bucket(bucket)
  local label = string.lower(tostring(bucket.window or bucket.period or bucket.id or bucket.name or ""))
  return string.find(label, "5h", 1, true) ~= nil or string.find(label, "hour", 1, true) ~= nil or string.find(label, "short", 1, true) ~= nil
end

local function query_gemini(ctx)
  if not ctx.settings.gemini_enabled then
    return {
      label = "GEMINI",
      primary = "已关闭",
      secondary = "在插件设置中启用 agy CLI 查询",
      badge = "",
      progress = 0,
      warning = false
    }
  end

  local res = ctx.cli_run("agy", { "usage", "--json" })
  if not res.ok then
    if res.error == "not_found" then
      return { label = "GEMINI", primary = "未安装 agy", secondary = "请安装 Antigravity CLI 或在设置中指定路径", badge = "异常", progress = 0, warning = true }
    elseif res.error == "configured_path_invalid" then
      return { label = "GEMINI", primary = "路径无效", secondary = "指定的 agy 路径不存在或不可执行", badge = "异常", progress = 0, warning = true }
    elseif res.error == "timeout" then
      return { label = "GEMINI", primary = "查询超时", secondary = "agy 配额查询超时，稍后重试", badge = "超时", progress = 0, warning = true }
    end
    local combined = string.lower((res.stderr or "") .. " " .. (res.stdout or ""))
    if string.find(combined, "login", 1, true) or string.find(combined, "sign in", 1, true) or string.find(combined, "unauthenticated", 1, true) or string.find(combined, "auth", 1, true) then
      return { label = "GEMINI", primary = "未登录", secondary = "请先在终端登录 Antigravity CLI", badge = "需登录", progress = 0, warning = true }
    end
    return { label = "GEMINI", primary = "查询失败", secondary = "agy 返回退出码 " .. tostring(res.exit_code), badge = "异常", progress = 0, warning = true }
  end

  local parsed, parse_err = ctx.json_parse(res.stdout or "")
  if type(parsed) ~= "table" then
    return { label = "GEMINI", primary = "格式异常", secondary = "agy 返回内容无法解析：" .. tostring(parse_err or ""), badge = "异常", progress = 0, warning = true }
  end

  -- Support agy v1.6+ envelope (command.data.groups) as well as data.groups / root groups
  local root = parsed
  if type(parsed.command) == "table" and type(parsed.command.data) == "table" then
    root = parsed.command.data
  elseif type(parsed.data) == "table" then
    root = parsed.data
  end

  local groups = root.groups or root.quotas or root.buckets or {}
  local selected_group = nil
  if type(groups) == "table" then
    for i = 1, #groups do
      local g = groups[i]
      if type(g) == "table" then
        local gname = string.lower(tostring(g.name or g.id or g.group or ""))
        if string.find(gname, "gemini", 1, true) then
          selected_group = g
          break
        end
        if selected_group == nil then
          selected_group = g
        end
      end
    end
  end

  local buckets = {}
  if type(selected_group) == "table" and type(selected_group.buckets) == "table" then
    buckets = selected_group.buckets
  elseif type(root.buckets) == "table" then
    buckets = root.buckets
  elseif type(selected_group) == "table" and (selected_group.remaining_fraction ~= nil or selected_group.remaining_percent ~= nil) then
    buckets = { selected_group }
  end

  local short_frac, short_reset = nil, nil
  local weekly_frac, weekly_reset = nil, nil
  for i = 1, #buckets do
    local b = buckets[i]
    if type(b) == "table" and b.disabled ~= true then
      local frac = read_fraction(b)
      if frac ~= nil then
        local reset_s = read_reset_seconds(ctx, b)
        if is_weekly_bucket(b) then
          if weekly_frac == nil or frac < weekly_frac then
            weekly_frac, weekly_reset = frac, reset_s
          end
        elseif is_short_bucket(b) or short_frac == nil then
          if short_frac == nil or frac < short_frac then
            short_frac, short_reset = frac, reset_s
          end
        end
      end
    end
  end

  local primary_frac = short_frac or weekly_frac
  if primary_frac == nil then
    return { label = "GEMINI", primary = "暂无数据", secondary = "未在 agy 输出中找到有效配额窗口", badge = "", progress = 0, warning = true }
  end

  local plan = root.plan or parsed.plan or (type(root.subscription) == "table" and root.subscription.tier) or nil
  local credits = root.credits_balance or root.ai_credits or root.credits
  local detail_parts = {}
  if type(plan) == "string" and #plan > 0 then detail_parts[#detail_parts + 1] = plan end
  if short_frac ~= nil and weekly_frac ~= nil then
    detail_parts[#detail_parts + 1] = "周剩余 " .. format_percent(weekly_frac)
  end
  if type(credits) == "number" then
    detail_parts[#detail_parts + 1] = string.format("积分 %.0f", credits)
  end
  local secondary = #detail_parts > 0 and table.concat(detail_parts, " · ") or "Antigravity 订阅配额"
  local reset_text = format_reset(short_reset or weekly_reset)
  local warn = primary_frac < 0.15 or (weekly_frac ~= nil and weekly_frac < 0.15)

  return {
    label = "GEMINI",
    primary = format_percent(primary_frac),
    secondary = secondary,
    badge = reset_text,
    progress = primary_frac,
    warning = warn
  }
end

local function query_deepseek(ctx)
  if not ctx.settings.deepseek_enabled then
    return {
      label = "DEEPSEEK",
      primary = "已关闭",
      secondary = "在插件设置中启用 API 余额查询",
      badge = "",
      warning = false
    }
  end

  if not ctx.has_secret("deepseek_api_key") then
    return {
      label = "DEEPSEEK",
      primary = "未配置",
      secondary = "在插件设置中填写 API Key（DPAPI 加密）",
      badge = "待配置",
      warning = false
    }
  end

  local res = ctx.http_get("https://api.deepseek.com/user/balance", {
    Authorization = "Bearer {{secret:deepseek_api_key}}",
    Accept = "application/json"
  })
  if not res.ok then
    if res.status == 401 or res.status == 403 then
      return { label = "DEEPSEEK", primary = "认证失败", secondary = "API 密钥无效或无权限", badge = "异常", warning = true }
    elseif res.status == 429 then
      return { label = "DEEPSEEK", primary = "频率受限", secondary = "请求过于频繁，稍后自动重试", badge = "限流", warning = true }
    elseif res.error == "timeout" then
      return { label = "DEEPSEEK", primary = "连接超时", secondary = "连接 DeepSeek API 超时", badge = "超时", warning = true }
    elseif res.error == "secret_decrypt_failed" then
      return { label = "DEEPSEEK", primary = "密钥异常", secondary = "本地密钥无法解密，请重新输入并保存", badge = "异常", warning = true }
    end
    return { label = "DEEPSEEK", primary = "查询失败", secondary = tostring(res.error or "无法连接 DeepSeek API"), badge = "异常", warning = true }
  end

  local parsed = ctx.json_parse(res.body or "")
  if type(parsed) ~= "table" then
    return { label = "DEEPSEEK", primary = "格式异常", secondary = "DeepSeek 响应无法解析", badge = "异常", warning = true }
  end

  local infos = parsed.balance_infos
  local chosen = nil
  if type(infos) == "table" then
    for i = 1, #infos do
      local entry = infos[i]
      if type(entry) == "table" then
        if chosen == nil or tostring(entry.currency) == "CNY" then
          chosen = entry
          if tostring(entry.currency) == "CNY" then break end
        end
      end
    end
  end

  if chosen == nil then
    return { label = "DEEPSEEK", primary = "暂无余额", secondary = "账号下无可用币种余额信息", badge = "", warning = true }
  end

  local currency = tostring(chosen.currency or "CNY")
  local total = tonumber(chosen.total_balance) or 0
  local granted = tonumber(chosen.granted_balance) or 0
  local topped = tonumber(chosen.topped_up_balance) or 0
  local available = parsed.is_available ~= false
  local warn = (not available) or total <= 0

  return {
    label = "DEEPSEEK",
    primary = format_money(currency, total),
    secondary = string.format("赠送 %s · 充值 %s", format_money(currency, granted), format_money(currency, topped)),
    badge = available and "可用" or "不可用",
    warning = warn
  }
end

function M.render(ctx)
  local gemini = query_gemini(ctx)
  local deepseek = query_deepseek(ctx)
  local mins = math.max(1, math.floor((ctx.refresh_seconds or 900) / 60 + 0.5))
  return {
    title = ctx.title,
    sections = { gemini, deepseek },
    footer = string.format("刚刚更新 · 每 %d 分钟 · 外部热加载插件", mins),
    warning = gemini.warning or deepseek.warning
  }
end

return M

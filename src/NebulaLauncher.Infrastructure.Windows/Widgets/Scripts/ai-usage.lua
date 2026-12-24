local function format_reset(seconds)
    if seconds == nil or seconds <= 0 then return "" end
    if seconds < 60 then return "即将重置" end
    if seconds < 3600 then return string.format("%dm 后重置", math.ceil(seconds / 60)) end
    if seconds < 86400 then
        local hours = math.floor(seconds / 3600)
        local minutes = math.floor((seconds % 3600) / 60)
        return minutes > 0 and string.format("%dh %dm 后重置", hours, minutes) or string.format("%dh 后重置", hours)
    end
    local days = math.floor(seconds / 86400)
    local hours = math.floor((seconds % 86400) / 3600)
    return hours > 0 and string.format("%dd %dh 后重置", days, hours) or string.format("%dd 后重置", days)
end

local function format_credits(value)
    if math.abs(value - math.floor(value + 0.5)) < 0.05 then
        return string.format("%.0f", value)
    end
    return string.format("%.1f", value)
end

local function currency_symbol(code)
    if code == "CNY" then return "¥" end
    if code == "USD" then return "$" end
    if code ~= nil and code ~= "" then return code .. " " end
    return ""
end

local function format_updated(age)
    if age == nil or age < 0 then return "等待查询" end
    if age < 60 then return "刚刚更新" end
    if age < 3600 then return string.format("%d 分钟前更新", math.floor(age / 60)) end
    return string.format("%d 小时前更新", math.floor(age / 3600))
end

return {
    render = function(state)
        local g_primary = "—"
        local g_secondary = ""
        local g_reset = ""
        local g_progress = 0
        local g_warning = false

        if state.gemini_state == "disabled" then
            g_primary = "已关闭"
        elseif state.gemini_state == "unconfigured" then
            g_secondary = "待检查 agy"
        elseif state.gemini_state == "error" then
            g_secondary = (state.gemini_error ~= nil and state.gemini_error ~= "") and state.gemini_error or "暂时无法读取"
            g_warning = true
        elseif state.gemini_state == "available" then
            local short = state.gemini_short
            local weekly = state.gemini_weekly
            local plan = state.gemini_plan
            local credits = state.gemini_credits
            if short ~= nil then
                g_primary = string.format("%.0f%%", short * 100)
                g_progress = short
                g_reset = format_reset(state.gemini_short_reset_s)
            elseif weekly ~= nil then
                g_primary = string.format("%.0f%%", weekly * 100)
                g_progress = weekly
                g_reset = format_reset(state.gemini_weekly_reset_s)
            elseif plan ~= nil and plan ~= "" then
                g_primary = plan
                g_progress = 1
            else
                g_primary = "正常"
                g_progress = 1
            end

            local parts = {}
            if short ~= nil and weekly ~= nil then
                table.insert(parts, string.format("周 %.0f%%", weekly * 100))
            end
            if credits ~= nil then
                table.insert(parts, "积分 " .. format_credits(credits))
            end
            if #parts == 0 and plan ~= nil and plan ~= "" and plan ~= g_primary then
                table.insert(parts, plan)
            end
            g_secondary = table.concat(parts, " · ")
            g_warning = (short ~= nil and short <= 0.15) or (weekly ~= nil and weekly <= 0.15)
        end

        local d_primary = "—"
        local d_detail = ""
        local d_status = ""
        local d_warning = false

        if state.deepseek_state == "disabled" then
            d_primary = "已关闭"
            d_status = "已关闭"
        elseif state.deepseek_state == "unconfigured" then
            d_primary = "未配置"
            d_detail = "在组件设置中填写 API Key"
            d_status = "未配置"
        elseif state.deepseek_state == "error" then
            d_detail = (state.deepseek_error ~= nil and state.deepseek_error ~= "") and state.deepseek_error or "暂时无法读取"
            d_status = "异常"
            d_warning = true
        elseif state.deepseek_state == "available" then
            local sym = currency_symbol(state.deepseek_currency)
            if state.deepseek_total ~= nil then
                d_primary = string.format("%s%.2f", sym, state.deepseek_total)
                d_detail = string.format("充值 %s%.2f · 赠送 %s%.2f", sym, state.deepseek_topped_up or 0, sym, state.deepseek_granted or 0)
            else
                d_detail = "无余额记录"
            end
            if state.deepseek_available == false then
                d_status = "余额不足"
                d_warning = true
            else
                d_status = "可用"
                d_warning = state.deepseek_total ~= nil and state.deepseek_total <= 5
            end
        end

        return {
            gemini_primary = g_primary,
            gemini_secondary = g_secondary,
            gemini_reset = g_reset,
            gemini_progress = g_progress,
            gemini_warning = g_warning,
            deepseek_primary = d_primary,
            deepseek_detail = d_detail,
            deepseek_status = d_status,
            deepseek_warning = d_warning,
            updated = format_updated(state.updated_age_s)
        }
    end
}

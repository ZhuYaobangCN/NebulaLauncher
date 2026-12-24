-- DateOnly day numbers avoid 23/25-hour daylight-saving day errors.
local function render(state, clock)
    local days = state.target_day - clock.today_day
    if days == 0 then
        return { value = "今天", caption = state.target_label, progress = 1, complete = true }
    elseif days < 0 then
        return { value = tostring(-days) .. " 天", caption = "已过去 · " .. state.target_label, progress = 1, complete = true }
    end
    return { value = tostring(days) .. " 天", caption = "距离 " .. state.target_label, progress = 0, complete = false }
end

return { render = render }

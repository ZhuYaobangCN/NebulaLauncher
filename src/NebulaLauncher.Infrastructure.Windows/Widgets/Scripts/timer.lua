-- State and time are plain values supplied by the host. No desktop or file APIs.
local function remaining(state, clock)
    if state.ends_at_ms ~= nil then
        return math.max(0, math.min(state.duration, math.ceil((state.ends_at_ms - clock.now_ms) / 1000)))
    end
    return math.max(0, math.min(state.duration, state.remaining))
end

local function render(state, clock)
    local seconds = remaining(state, clock)
    local hours = math.floor(seconds / 3600)
    local minutes = math.floor((seconds % 3600) / 60)
    local value = string.format("%02d:%02d:%02d", hours, minutes, seconds % 60)
    local caption = "待开始"
    if seconds == 0 then caption = "时间到"
    elseif state.ends_at_ms ~= nil then caption = "计时中"
    elseif seconds < state.duration then caption = "已暂停" end
    return { value = value, caption = caption, progress = 1 - seconds / state.duration, complete = seconds == 0 }
end

local function apply(state, clock, action)
    local seconds = remaining(state, clock)
    if action == "start" then
        if state.ends_at_ms ~= nil and seconds > 0 then
            return { remaining = state.remaining, ends_at_ms = state.ends_at_ms }
        end
        if seconds == 0 then seconds = state.duration end
        return { remaining = seconds, ends_at_ms = clock.now_ms + seconds * 1000 }
    elseif action == "pause" then
        return { remaining = seconds }
    elseif action == "reset" then
        return { remaining = state.duration }
    end
    error("unsupported timer action")
end

return { render = render, apply = apply }

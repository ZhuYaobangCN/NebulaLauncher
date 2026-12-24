local bands = 32
local floor_db = -72

return {
    render = function(state)
        local values = state.magnitudes or {}
        local previous = state.previous or {}
        local elapsed = math.max(0, math.min(state.elapsed or 0, 0.25))
        local result = {}
        local silent = true
        for index = 1, bands do
            local amplitude = values[index] or 0
            local target = 0
            if amplitude > 0 then
                local decibels = 20 * math.log(amplitude) / math.log(10)
                target = math.max(0, math.min(1, (decibels - floor_db) / -floor_db))
            end
            if target > 0 then silent = false end
            local old = previous[index] or 0
            local time_constant = target > old and 0.035 or 0.22
            local level = old + (target - old) * (1 - math.exp(-elapsed / time_constant))
            result[index] = level < 0.001 and 0 or math.min(1, level)
        end
        return {
            bars = result, silent = silent,
            value = "音频频谱", caption = "系统输出", progress = 0, complete = false
        }
    end
}

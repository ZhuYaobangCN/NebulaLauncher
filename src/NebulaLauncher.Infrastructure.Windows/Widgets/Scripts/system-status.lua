local units = { "B", "KiB", "MiB", "GiB", "TiB", "PiB", "EiB" }

local function unit(value)
    local index = 1
    while value >= 1024 and index < #units do
        value = value / 1024
        index = index + 1
    end
    return value, index
end

local function rate(value)
    if value == nil then return "—" end
    local scaled, index = unit(value)
    if index == 1 then return string.format("%.0f B/s", scaled) end
    return string.format("%.1f %s/s", scaled, units[index])
end

return {
    network_scale = function(value) return rate(value) end,
    render = function(state)
        local cpu = state.cpu
        local fraction = nil
        local detail = "—"
        if state.memory_used ~= nil and state.memory_total ~= nil then
            fraction = state.memory_used / state.memory_total
            local _, index = unit(state.memory_total)
            local divisor = 1024 ^ (index - 1)
            detail = string.format("%.1f / %.1f %s", state.memory_used / divisor,
                state.memory_total / divisor, units[index])
        end
        return {
            cpu = cpu ~= nil and string.format("%.0f%%", cpu) or "—",
            memory = fraction ~= nil and string.format("%.0f%%", fraction * 100) or "—",
            memory_detail = detail,
            upload = rate(state.upload),
            download = rate(state.download),
            cpu_progress = cpu ~= nil and cpu / 100 or 0,
            memory_progress = fraction or 0
        }
    end
}

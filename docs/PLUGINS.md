# 外部热加载插件指南（免重装扩展）

Nebula Launcher（自 `0.1.0-beta.6` 起）内置 **外部插件引擎 v1**：无需重新编译或重装主程序，即可通过纯文本 `manifest.json` + `plugin.lua`（或 `.zip` 插件包）在本地安装、启用、热更新或卸载新插件。

---

## 1. 用户如何安装与热更新插件（无需重装主程序）

1. 按 `Ctrl + Alt + Space` 打开星云启动器，点击右上角 **组件** 打开「组件装配」面板。
2. 在顶部的 **外部插件（免重装热装配）** 区域点击 **导入插件…**，选择插件 `.zip` 包或插件目录中的 `manifest.json`。
3. 审阅弹窗中列出的**声明权限**（如允许访问的 HTTPS 接口、只读 CLI 命令白名单），确认后立即装配生效。
4. 插件文件保存在 `%LOCALAPPDATA%\NebulaLauncher\plugins\<插件ID>\`；点击 **打开插件目录** 可直接浏览或编辑 `plugin.lua`。
5. 修改脚本后无需重启或重装主程序：点击卡片右上角 **刷新**、在插件设置中点 **重载脚本（无需重装）**，或在「组件装配」点 **重新扫描** 即可立即生效。
6. 关闭全部外部插件时，主程序会自动卸载外部插件宿主与运行环境，不常驻后台资源。

---

## 2. 插件包结构

每个外部插件都是独立文件夹（或打包为 `.zip`）：

```text
my-plugin/
├── manifest.json    # 元数据、窗口尺寸、权限白名单、声明式设置项
└── plugin.lua       # 沙箱 Lua 逻辑（返回包含 render(ctx) 的表）
```

官方首个外部插件示例位于仓库 [`plugins/ai-usage/`](../plugins/ai-usage/)（实时查询 Antigravity `agy usage --json` Gemini 订阅配额与 DeepSeek API 余额）。

---

## 3. `manifest.json` 规范（`schemaVersion: 1`）

```json
{
  "schemaVersion": 1,
  "id": "my-status-card",
  "name": "我的状态卡",
  "version": "1.0.0",
  "description": "一句话说明插件用途",
  "author": "YourName",
  "entry": "plugin.lua",
  "placement": "Desktop",
  "defaultWidth": 360,
  "defaultHeight": 200,
  "refreshIntervalSeconds": 300,
  "refreshIntervalSettingKey": "refresh_minutes",
  "permissions": {
    "https": [
      "https://api.example.com/v1/status"
    ],
    "cli": [
      {
        "id": "mytool",
        "executable": "mytool",
        "pathSettingKey": "tool_path",
        "allowedArgs": [
          [ "status", "--json" ]
        ]
      }
    ]
  },
  "settings": [
    { "key": "refresh_minutes", "type": "Integer", "label": "刷新间隔（分钟）", "default": "5", "min": 1, "max": 1440 },
    { "key": "enabled_check", "type": "Boolean", "label": "启用查询", "default": "true" },
    { "key": "tool_path", "type": "Text", "label": "工具路径（留空自动查找）", "default": "" },
    { "key": "mode", "type": "Select", "label": "模式", "default": "compact", "options": ["compact", "detail"] },
    { "key": "api_key", "type": "Secret", "label": "API Key", "default": "" }
  ]
}
```

### 字段说明

- `placement`：`Desktop`（位于桌面图标下方，直接拖动与点击）或 `Floating`（置顶透明穿透，按住 `Ctrl + Alt` 操作）。
- `settings` 支持 5 种声明式类型，主程序自动渲染对应设置表单与校验：`Text`、`Integer`、`Boolean`、`Select`、`Secret`（使用当前用户 Windows DPAPI 加密存储）。
- `permissions`：默认零权限。若需要网络或只读命令，必须在 `permissions.https` / `permissions.cli` 精确声明；首次启用或权限指纹变更时强制要求用户确认。

---

## 4. `plugin.lua` 沙箱接口

`plugin.lua` 运行在受限的 MoonSharp Lua 沙箱中（仅开放 `Basic` / `Math` / `String` / `Table`，禁用 `os` / `io` / `load` / `require` / CLR 类型，并带单次执行指令预算），需返回包含 `render(ctx)` 的表：

### `ctx` 可用字段与方法

| 成员 | 说明 |
| --- | --- |
| `ctx.plugin_id` / `ctx.title` | 插件 ID 与用户自定义显示名称 |
| `ctx.now_utc` / `ctx.now_unix` | 当前 UTC ISO-8601 字符串 / Unix 秒级时间戳 |
| `ctx.refresh_seconds` | 当前生效的刷新周期（秒） |
| `ctx.settings` | 非密钥配置项键值表（已按声明类型转换；**绝不包含 `Secret` 明文**） |
| `ctx.has_secret(key)` | 返回布尔值，判断指定 `Secret` 配置键是否已保存密钥 |
| `ctx.parse_iso_unix(iso)` | 将 ISO-8601 时间字符串解析为 Unix 秒数（失败返回 `nil`） |
| `ctx.json_parse(text)` | 安全解析 JSON 字符串为 Lua 表，返回 `(value, err)` |
| `ctx.http_get(url, headers?)` | 仅允许访问 `permissions.https` 白名单地址（禁自动重定向，10 秒超时，256 KB 上限）。请求头值中的 `{{secret:<key>}}` 由 C# 宿主解密后直接注入，Lua 永远无法读取明文。返回 `{ ok, status, body, error }` |
| `ctx.cli_run(cliId, args)` | 仅允许执行 `permissions.cli` 中声明的 `cliId` 与完全匹配的 `allowedArgs` 参数组（12 秒超时，256 KB 上限）。返回 `{ ok, exit_code, stdout, stderr, error }` |

### `render(ctx)` 返回结构

```lua
return {
  render = function(ctx)
    return {
      title = ctx.title,
      sections = {
        {
          label = "SERVICE",
          primary = "99.9%",
          secondary = "延迟 18ms · 正常",
          badge = "在线",
          progress = 0.999,   -- 可选：0..1 细进度条
          warning = false     -- 可选：true 时高亮琥珀色提醒
        }
      },
      footer = "刚刚更新 · 每 5 分钟",
      warning = false,
      error = nil             -- 可选：错误提示文本
    }
  end
}
```

---

## 5. 安全边界

- **无原生二进制执行**：外部插件仅允许纯文本 `manifest.json` + `.lua` 脚本，不加载外部 `.dll` 或 `.exe`。
- **路径与压缩包防护**：导入 `.zip` 或目录时拒绝 `..` 路径穿越、符号链接/重解析点、超过 64 个文件或 2 MB 总大小限制。
- **密钥隔离**：`Secret` 字段以当前用户 Windows DPAPI 加密保存，不写入快捷方式备份 ZIP，且由宿主在发起白名单 HTTPS 请求时替换 `{{secret:<key>}}`，脚本本体无法读取明文。
- **零权限默认**：未声明权限的插件完全离线运行；修改 `manifest.json` 权限列表会导致 SHA-256 权限指纹变化，宿主会拒绝执行直到用户重新确认。

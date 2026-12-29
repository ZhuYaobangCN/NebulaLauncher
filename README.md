<div align="center">

<img src="docs/assets/nebula-mark.svg" alt="Nebula Launcher 项目图标" width="96" height="96">

# Nebula Launcher · 星云启动器

**把散落各处的 Windows 应用聚成一片星云，按一下快捷键，悬停分类或敲首字母就能秒开。**

蜂窝分类启动 · 英文/拼音首字母秒搜 · Win11 风格右键规则 · 轻量桌面小组件

[![Version: 0.1.0-beta.5](https://img.shields.io/badge/Preview-0.1.0--beta.5-27866b?style=for-the-badge)](https://github.com/ZhuYaobangCN/NebulaLauncher/releases/tag/v0.1.0-beta.5)
[![CI](https://img.shields.io/github/actions/workflow/status/ZhuYaobangCN/NebulaLauncher/ci.yml?branch=main&style=for-the-badge&label=CI)](https://github.com/ZhuYaobangCN/NebulaLauncher/actions/workflows/ci.yml)
![Windows 11 x64](https://img.shields.io/badge/Windows-11%20x64-4385be?style=for-the-badge)
![.NET 10 / WPF](https://img.shields.io/badge/.NET-10%20%2F%20WPF-7057b8?style=for-the-badge)
[![License: MIT](https://img.shields.io/badge/License-MIT-27866b?style=for-the-badge)](LICENSE)

<sub><b>English Summary:</b> Nebula Launcher is an open-source, local-first, zero-telemetry Windows 11 x64 honeycomb application launcher & lightweight desktop widget suite (.NET 10 / WPF / MIT). Download the latest Beta installer from <a href="https://github.com/ZhuYaobangCN/NebulaLauncher/releases">GitHub Releases</a> · Read our <a href="docs/CODE_SIGNING_POLICY.md">Code signing policy</a>.</sub>

[这是用来做什么的](#这是用来做什么的) · [30 秒上手指南](#30-秒上手怎么用) · [核心功能](#核心功能一览) · [外部热加载插件](docs/PLUGINS.md) · [安装与运行](#安装与从源码运行) · [使用指南](docs/USER_GUIDE.md) · [代码签名与隐私](docs/CODE_SIGNING_POLICY.md)

</div>

---

## 这是用来做什么的

**Nebula Launcher（星云启动器）** 是一款面向 **Windows 11 x64** 的轻量桌面应用启动器与桌面小组件工具，解决日常桌面最常见的三个痛点：

1. **桌面图标堆满、开始菜单翻不到软件**：按下全局快捷键 `Ctrl + Alt + Space`，屏幕中央立即展开六边形星云分类。鼠标自动居中出发，滑到对应分类即可展开应用，或者直接敲英文 / 中文拼音首字母秒开。
2. **不同软件需要不同的启动参数、输入法或代理环境**：右键任意应用图标，在指针处就地弹出紧凑的 Win11 风格菜单：一键本次管理员运行，或展开独立设置窗口为该软件单独绑定启动参数、自定义图标、切换前台自动切输入法，以及 Clash Verge Rev 代理检查条件。
3. **想在桌面常驻实用状态，又不想装一堆臃肿托盘工具**：内置可选桌面小组件：时长/日期倒计时、CPU/内存/网速 60 秒实时曲线、音频频谱、AI 额度（Gemini 配额 / DeepSeek 余额）与屏幕翻转、临时锁屏，全部独立开关、可自由拖动与等比缩放。

<table>
  <tr>
    <td width="50%" align="center">
      <img src="docs/assets/preview-overview.jpg" alt="Nebula Launcher 星云分类总览界面" width="100%"><br>
      <sub>总览界面：顶部 10 槽最近使用 · 左侧媒体库 · 双扇区星云分类</sub>
    </td>
    <td width="50%" align="center">
      <img src="docs/assets/preview-expanded.jpg" alt="Nebula Launcher 悬停展开分类应用" width="100%"><br>
      <sub>悬停分类自动展开六边形应用（演示含自选本地壁纸效果；默认安装包内置原创深空星云壁纸）</sub>
    </td>
  </tr>
</table>

---

## 30 秒上手：怎么用

### 1. 呼出与打开应用（三种方式任选）

- **方式 A · 鼠标悬停展开**：按 `Ctrl + Alt + Space` 呼出启动器（鼠标自动归中） → 将鼠标移到任意六边形分类上自动展开该组应用 → **左键点击**即可启动（如果软件已经在运行，默认优先切回已有窗口，多窗口时弹出窗口列表供选择）。
- **方式 B · 纯键盘首字母秒搜**：呼出后无需移动鼠标，直接按 **`A–Z`** 按应用英文或中文**拼音首字母**检索，按 **`;`** 检索数字、标点或符号开头的应用；再按同键或 `Shift + 同键` 轮换选中，方向键跨分类移动，按 `Enter` 打开。
- **方式 C · 顶部最近使用数字键**：画面顶部固定保留 10 个最近使用槽位，呼出后直接按主键盘或小键盘 **`1–9`、`0`** 即可秒开对应应用。

> **小提示**：展开分类后，鼠标经过空白缝隙不会误收起；**空白处右键**或按 `Backspace` 返回分类总览，总览下右键或按 `Esc` 收起回系统托盘。

---

### 2. 右键应用图标：快捷操作与独立详细设置

右键任意应用图标（分类内、搜索结果或顶部最近使用行均可），会在鼠标指针处就地弹出紧凑菜单，临近屏幕边缘自动向内翻转：

- 直接点击 **打开**、**以管理员身份运行**（仅本次提权，不改长期配置）或 **删除**（仅从启动器可逆隐藏，保留原快捷方式和程序，随时可撤销或恢复）。
- 点击 **启动方式 / 应用图标 / 固定输入法 / 网络环境** 任一项（右侧直接预览当前配置摘要），即可展开独立的分页详细设置窗口进行深度配置。

<table>
  <tr>
    <td width="50%" align="center">
      <img src="docs/assets/preview-context-menu.jpg" alt="Win11 风格就地展开右键菜单" width="100%"><br>
      <sub>右键图标就地展开紧凑菜单（含运行状态点与配置摘要）</sub>
    </td>
    <td width="50%" align="center">
      <img src="docs/assets/preview-app-settings.jpg" alt="应用独立详细设置窗口" width="100%"><br>
      <sub>点击复杂设置项展开独立分页详细设置窗口</sub>
    </td>
  </tr>
</table>

---

### 3. 自由调整布局与启用桌面小组件

- **自由拖拽排版**：在任意分类或应用图标上**左键长按约 0.5 秒**即可进入布局调整模式，拖动磁贴自动吸附六边形网格（重叠即交换），也可拖到顶部跨分类移动或拖到底部移除；操作完成后顶部提供 **↶ 撤销** 快捷按钮。
- **导入与整理来源**：打开右上角 **设置 → 文件与来源**，可刷新开始菜单与 Windows 商店应用、添加自选扫描文件夹、手动批量导入快捷方式/程序，或导出/导入 ZIP 配置备份。
- **按需装配组件与外部热加载插件**：点击右上角 **组件** 打开「组件装配」面板，按需启用或卸载可选功能（未装配模块自动释放后台宿主与钩子），并支持直接点击 **导入插件…** 安装 `.zip` 或 `manifest.json` + `plugin.lua` 外部插件，**后续扩展新插件无需重装主程序**（详见 [外部热加载插件指南](docs/PLUGINS.md)）。
  - **系统状态 / 音频频谱 / 外部 AI 额度插件**：贴合在桌面文件图标下方，直接左键拖动、右下角缩放与点击设置；
  - **时长倒计时 / 日期倒计时**：置顶显示，平时点击穿透不挡操作，按住 `Ctrl + Alt` 可点击按钮、拖动或缩放。

<p align="center">
  <img src="docs/assets/preview-widgets.jpg" alt="小组件统一管理面板" width="84%">
</p>

---

### 常用快捷键与鼠标操作速查

| 默认按键 / 手势 | 作用 |
| --- | --- |
| `Ctrl + Alt + Space` | 全局呼出 / 收起启动器（可在设置中修改） |
| 悬停分类 → 左键应用 | 展开分类并打开或切回应用 |
| `A–Z` / `;` | 按英文或拼音首字母 / 数字与符号检索应用 |
| 再按同检索键 / `Shift + 同键` | 检索结果下一项 / 上一项（首尾循环） |
| `← → ↑ ↓` / `Enter` | 键盘选择磁贴 / 展开分类或启动应用 |
| `1–9`、`0` | 直接打开顶部「最近使用」对应槽位 |
| 空白处右键 / `Backspace` | 从分类或检索返回总览；总览中右键收起 |
| 应用图标右键 | 就地弹出快捷菜单与展开独立详细设置窗口 |
| 左键长按磁贴（约 0.5 秒） | 进入自由布局调整，松手自动保存 |
| `Esc` | 优先关闭当前菜单/面板或取消拖动，再收起启动器 |
| `Ctrl + Alt + ↑` | 屏幕翻转 180° / 恢复原方向（可在小组件中开关） |
| `Ctrl + Shift + L` | 临时锁定桌面输入 / 再次按下解锁（可在小组件中开关） |

完整操作说明与边界细节请参阅 [完整使用指南](docs/USER_GUIDE.md) 和 [小组件说明](docs/WIDGETS.md)。

---

## 核心功能一览

| 模块 | 主要能力 |
| --- | --- |
| **多来源自动收录** | 自动扫描个人与公共开始菜单、当前用户 Windows 已注册商店应用，支持添加自选文件夹（可选变更自动同步）及手动批量导入快捷方式/程序/文件。 |
| **蜂窝交互与运行状态** | 自动按功能分组与蜂窝排布；正在运行的软件通过原有六边形分段边框直接提示（青色表示有可切回窗口，橙色表示后台驻留），点击优先切回窗口。 |
| **应用专属规则** | 按应用独立保存启动参数、工作目录、管理员选项、自定义图标、前台自动切换输入法，以及 Clash Verge Rev（本机 Mihomo 接口）代理/节点启动前检查。 |
| **最近使用与媒体库** | 顶部固定 10 槽最近使用（支持数字键秒开与窄屏横向滚动）；左侧直边竖向媒体库一键用资源管理器打开常用文件夹。 |
| **高频优先与预设皮肤** | 本地记录启动频次与最近使用时间，分类内未手动固定的应用自动按高频→低频排入离中心最近的内圈；内置 5 套整套界面皮肤预设（深空星云、极光翡翠、曜石暗金、暮光星玫、霜白轻雾）与程序生成背景，仍支持自选本地壁纸覆盖。 |
| **轻盈核心与免重装外部插件** | 桌面小组件、Clash 网络规则、前台固定输入法、屏幕翻转与临时锁屏全部在「组件装配」按需懒加载与即时释放；支持在本地 `plugins/` 目录热加载 `manifest.json` + `plugin.lua` 外部插件（沙箱运行、HTTPS/CLI 白名单权限确认、DPAPI 密钥隔离），内置首个外部插件包 [`plugins/ai-usage/`](plugins/ai-usage/)（Gemini 订阅配额 + DeepSeek API 余额），详见 [插件指南](docs/PLUGINS.md)。 |

---

## 安装与从源码运行

### 系统要求

- **操作系统**：Windows 11 x64（Windows 10 / x86 / ARM64 暂未验证）。
- **运行时**：安装器不捆绑 .NET，需系统共享 **x64 .NET 10 Windows Desktop Runtime（最低 10.0.14）**；缺少兼容版本时，安装向导会自动从微软官方地址下载并校验 SHA256 后补装。
- **安装与数据隔离**：日常运行仅需普通用户权限；程序默认安装至 `C:\Program Files\Nebula Launcher`，个人配置、布局、快捷方式和图标全部独立保存在 `%LOCALAPPDATA%\NebulaLauncher\`。覆盖升级自动保留用户数据，卸载可选择保留数据。

> 升级前请先从系统托盘正常「退出」运行中的旧版，再运行新版安装器覆盖原目录。详细说明见 [发行指南](docs/RELEASING.md) 与 [安装器方案](docs/INSTALLER_PLAN.md)。

### 从源码构建与体验演示模式

准备 **Windows 11** 与 **.NET SDK 10.0.300 或更新的 10.0 SDK**，在仓库根目录执行：

```powershell
# 完整编译与自动化校验
powershell -NoProfile -ExecutionPolicy Bypass -File .\scripts\build.ps1 -Configuration Release -Verify

# 启动独立演示模式（使用内置示例数据，不扫描本机程序、不启动外部应用）
powershell -NoProfile -ExecutionPolicy Bypass -File .\scripts\run.ps1 -Configuration Release -Demo
```

> 正式扫描本机应用启动请去掉 `-Demo` 参数（可配合 `--data-dir <路径>` 使用隔离数据目录测试）。完整构建、测试与打包流程见 [贡献指南](CONTRIBUTING.md) 与 [发行指南](docs/RELEASING.md)。

---

## 隐私、代码签名与开源许可

- **本地优先、零遥测**：软件不收集遥测或统计数据，不自动上传配置或日志；代理检查仅访问用户配置的本机回环接口，AI 额度组件默认关闭且 DeepSeek API Key 经 Windows 当前用户 DPAPI 加密存储在本地、不写入备份 ZIP。
- **代码签名（Code signing policy）**：面向公开开源发行版接入 **SignPath Foundation** 免费开源代码签名流水线（通过 GitHub Actions 官方托管 Runner 自动构建并经人工审批签发，详见 [Code signing policy](docs/CODE_SIGNING_POLICY.md)）。
  > Free code signing provided by [SignPath.io](https://signpath.io), certificate by [SignPath Foundation](https://signpath.org) (for official signed CI releases once approved).
- **开源许可**：项目源码、原创图标与程序生成的默认深空星云壁纸采用 [MIT 许可证](LICENSE)（维护者：**EterMory / ZhuYaobangCN**）。第三方运行依赖、Unicode Unihan 数据与 Inno Setup 构建工具声明详见 [THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md) 和 [依赖清单](docs/DEPENDENCIES.md)。

[架构说明](docs/ARCHITECTURE.md) · [需求基准](docs/REQUIREMENTS.md) · [验证记录](docs/VALIDATION.md) · [路线图](docs/ROADMAP.md) · [更新记录](CHANGELOG.md)

# 代码签名策略与隐私声明（Code Signing Policy & Privacy）

本文档说明 **Nebula Launcher（星云启动器）** 面向公开开源发行时的代码签名策略、团队角色、签名范围与隐私声明，并作为申请与接入 **SignPath Foundation** 免费开源代码签名服务的公开依据。

> **Code Signing Attribution（适用于经 SignPath 签名的官方公开版本）**
>
> Free code signing provided by [SignPath.io](https://signpath.io), certificate by [SignPath Foundation](https://signpath.org).
>
> （注：本地开发构建与离线生成的本地候选安装包未经过 SignPath 云端签名，构建清单中明确标记为 `Signed=false`。）

## 1. 团队角色与审批机制（Team Roles）

为保障公开签发产物的供应链安全，本项目按以下角色分工管理代码与签发流程；所有具备仓库写入权限、审阅权限或 SignPath 审批权限的账户均须在 GitHub 与 SignPath 启用多因素认证（MFA）：

| 角色 | 成员 | 职责 |
| --- | --- | --- |
| Authors / Committers | EterMory（ZhuYaobangCN） | 维护源码、构建脚本与 GitHub Actions 发布流水线。 |
| Reviewers | EterMory（ZhuYaobangCN） | 在合并外部贡献或依赖更新前进行代码审阅与验证。 |
| Approvers | EterMory（ZhuYaobangCN） | 核对 GitHub Actions 官方托管 Runner 构建来源与变更摘要后，在 SignPath 控制台人工批准每一次正式发布签名请求（`release-signing`）。 |

## 2. 签名范围与构建溯源（Signing Scope & Provenance）

官方签名产物仅从公开 GitHub 仓库的官方托管 `windows-latest` Runner 经由 [.github/workflows/release-signpath.yml](../.github/workflows/release-signpath.yml) 与 [scripts/signpath-release.ps1](../scripts/signpath-release.ps1) 自动构建，不使用本地上传或自托管 Runner 申请正式签名。

签名采用双阶段流程：

1. **阶段一（自研二进制 `app-binaries`）**：对项目自身编译生成的 6 个一等 Windows PE 文件执行 Authenticode 签名并附带 RFC 3161 时间戳：
   - `application/NebulaLauncher.App.exe`
   - `application/NebulaLauncher.App.dll`
   - `application/NebulaLauncher.Application.dll`
   - `application/NebulaLauncher.Core.dll`
   - `application/NebulaLauncher.Infrastructure.Windows.dll`
   - `maintenance/NebulaLauncher.Maintenance.exe`
2. **阶段二（安装包 `installer-exe`）**：将阶段一已签名并通过完整性核验的应用文件与维护工具交给官方 Inno Setup `7.1.0`（构建时核验 SHA256 与 `Pyrsys B.V.` 数字签名）打包后，再对最终安装包提交 SignPath 签名：
   - `NebulaLauncher-<version>-win-x64-setup.exe`

**不重新签名的内容**：来自锁定 NuGet 依赖包的第三方程序集与原生库（`CommunityToolkit.Mvvm.dll`、`Microsoft.Data.Sqlite.dll`、`MoonSharp.Interpreter.dll`、`SQLitePCLRaw.*.dll`、`e_sqlite3.dll`）保持上游原样，不二次重签。

## 3. 隐私政策（Privacy Policy）

Nebula Launcher 是一款本地运行的 Windows 桌面应用启动器与桌面小组件工具：

- **不采集遥测数据**：软件不包含任何使用统计、埋点、广告、崩溃自动上报或后台自动检查更新。
- **数据完全保存在本地**：配置、分类、布局、托管快捷方式、自定义图标、最近使用记录与诊断日志默认保存在当前用户的 `%LOCALAPPDATA%\NebulaLauncher\`，不会自动上传至任何服务器。
- **可选网络与外部访问边界（仅在用户主动启用或配置时发生）**：
  1. **网络启动条件**：仅访问用户显式配置的本机回环地址（`127.0.0.1`）Clash Verge Rev / Mihomo 控制接口，不连接外部代理面板。
  2. **AI 额度桌面小组件（默认关闭）**：启用并配置后，仅访问官方 DeepSeek 余额查询接口（`https://api.deepseek.com/user/balance`，禁用自动重定向；用户填写的 API Key 使用 Windows 当前用户 DPAPI 加密保存在本地，不落明文、不进备份 ZIP）及调用本机已安装的 Antigravity CLI 只读查询命令（`agy usage --json`）。
  3. **安装器运行时补装**：仅在目标系统缺少兼容的 x64 `.NET 10 Windows Desktop Runtime`（最低 `10.0.14`）时，从微软官方固定地址（`builds.dotnet.microsoft.com`）下载运行时安装程序并核对固定 SHA256 摘要后执行。

## 4. SignPath Artifact Configuration 参考

在 SignPath 控制台为项目创建两个 Artifact Configuration，与 [.github/workflows/release-signpath.yml](../.github/workflows/release-signpath.yml) 中的 `artifact-configuration-slug` 保持一致：

1. **`app-binaries`**（ZIP 归档签名，签包内 6 个自研文件）：
   ```xml
   <artifact-configuration xmlns="http://signpath.io/artifact-configuration/v1">
     <zip-file>
       <file path="application/NebulaLauncher.App.exe"><pe-file /></file>
       <file path="application/NebulaLauncher.App.dll"><pe-file /></file>
       <file path="application/NebulaLauncher.Application.dll"><pe-file /></file>
       <file path="application/NebulaLauncher.Core.dll"><pe-file /></file>
       <file path="application/NebulaLauncher.Infrastructure.Windows.dll"><pe-file /></file>
       <file path="maintenance/NebulaLauncher.Maintenance.exe"><pe-file /></file>
     </zip-file>
   </artifact-configuration>
   ```
2. **`installer-exe`**（单个安装包签名）：
   ```xml
   <artifact-configuration xmlns="http://signpath.io/artifact-configuration/v1">
     <pe-file />
   </artifact-configuration>
   ```

GitHub 仓库需配置的凭据与变量（均不写入源码库）：

| 名称 | 类型 | 说明 |
| --- | --- | --- |
| `SIGNPATH_API_TOKEN` | Repository Secret | SignPath CI 用户的 API Token。 |
| `SIGNPATH_ORGANIZATION_ID` | Repository Variable | SignPath Foundation 批准后分配的 Organization ID。 |
| `SIGNPATH_PROJECT_SLUG` | Repository Variable | SignPath 控制台中的项目标识（例如 `nebula-launcher`）。 |

## 5. 公开合规与申请步骤

1. **内置资源开源合规（已完成）**：默认壁纸 `src/NebulaLauncher.App/Assets/nebula-wallpaper.png` 已替换为由 [scripts/generate-default-wallpaper.ps1](../scripts/generate-default-wallpaper.ps1) 程序生成的原创 MIT 许可深空星云壁纸，且公开仓库主分支使用干净的发布基线历史（不含任何来源未确认的历史图片资源）。
2. **启用双因素认证（MFA）**：在 GitHub 与 SignPath 账户上均开启 MFA。
3. **完成 SignPath 申请与审批**：对照 [SignPath Foundation 条款](https://signpath.org/terms) 确认条件后，前往 [signpath.org/apply](https://signpath.org/apply) 提交开源项目申请，安装 SignPath GitHub App，待审批通过后先用 `test-signing` 策略试跑一次工作流，再切换 `release-signing` 人工审批签发正式版。

# 发行指南

目标版本 **0.1.0-beta.5 · Windows 11 x64**。本页说明如何准备、检查和交付安装包；当前已基于原创 MIT 默认壁纸重建干净候选并作为 GitHub Pre-release（`v0.1.0-beta.5`）公开。

## 当前进度

| 项目 | 状态 |
| --- | --- |
| 功能与自动化 | 新增 AI 额度小组件、右键一次性管理员启动、Win11 风格就地展开右键菜单与独立详细设置窗口，并替换内置默认壁纸为原创 MIT 深空星云壁纸；1412 项 xUnit（进程内执行器）、全部 DesktopChecks 和 14 个脚本检查通过，七项目构建零警告、零错误。 |
| 公开 Beta 产物 | 从公开分支干净提交 `544326a` 重新构建 `0.1.0-beta.5`；30 个应用文件、12 个维护内嵌条目、28 项构建输入、全部 6 个自研二进制统一元数据、两份清单及相关摘要复核通过，继续不捆绑运行时。 |
| 运行时与升级 | 最低 x64 .NET 10 桌面运行时为 10.0.14；数值升级版本为 0.1.0.5，升级保留用户数据。 |
| 版本说明 | [beta.5 说明](releases/0.1.0-beta.5.md)记录本轮公开预发布状态；[beta.4](releases/0.1.0-beta.4.md)及更早候选保留历史产物和实际检查范围。 |

详细证据见[验证记录](VALIDATION.md)，待办见[发布前审查清单](PUBLICATION_CHECKLIST.md)。当前安装器为 `NebulaLauncher-0.1.0-beta.5-win-x64-setup.exe`，**5,441,022 字节（约 5.19 MiB）**。

SHA256：

```text
23293e95e57707b5611925e8e6fc1bca138c87e432c76f492a5f7d971ca2f17e
```

来源为公开主分支干净提交 `544326a2981fe1639a768bf6f00a99d234cfeba2`，`SourceDirty=false`、`SelfContained=false`；数值升级版本为 `0.1.0.5`，最低 x64 桌面运行时为 `10.0.14`。当前安装器未签名，`CleanMachineValidated=false`。后续纯文档提交只记录结果，不改变安装包来源；尚未执行干净无 .NET 快照、卸载重装、实机联网查询或多屏混合 DPI 验收。

## beta.4 历史候选

| 项目 | 状态 |
| --- | --- |
| 功能与自动化 | 两种倒计时置顶、系统状态和音频频谱保留桌面层；完整检查通过 1375 项 xUnit、全部 DesktopChecks 和 12 个脚本检查，七项目构建零警告、零错误。 |
| 本地候选 | 从干净提交 `b397a0b` 生成 beta.4；30 个应用文件、12 个维护内嵌条目、28 项构建输入、两份清单及相关摘要复核通过，继续不捆绑运行时。 |
| 运行时与升级 | 最低 x64 .NET 10 桌面运行时为 10.0.14；数值升级版本为 0.1.0.4，升级保留用户数据。 |
| 版本说明 | [beta.4 说明](releases/0.1.0-beta.4.md)记录本轮状态；[beta.3](releases/0.1.0-beta.3.md)及更早候选保留历史产物和实际检查范围。 |

详细证据见[验证记录](VALIDATION.md)，待办见[发布前审查清单](PUBLICATION_CHECKLIST.md)。历史安装器为 `NebulaLauncher-0.1.0-beta.4-win-x64-setup.exe`，**4,484,726 字节（约 4.28 MiB）**。

SHA256：

```text
89c05c7e38bacb6fc4efb4d19710745fd48c71a41f43c163833d386a8e5cb896
```

来源为干净提交 `b397a0b90f875b6da59c65f47504a30dbcba29df`，`SourceDirty=false`、`SelfContained=false`；数值升级版本为 `0.1.0.4`，最低 x64 桌面运行时为 `10.0.14`。当前安装器未签名，`CleanMachineValidated=false`。后续纯文档提交只记录结果，不改变安装包来源；尚未执行 beta.4 实际安装、升级、卸载、全屏覆盖关系或多屏混合 DPI 验收。

## beta.3 历史候选

| 项目 | 状态 |
| --- | --- |
| 功能与自动化 | beta.3 完整检查通过 1373 项 xUnit、全部 DesktopChecks 和 12 个脚本检查，七项目构建零警告、零错误。beta.2 的历史结果保留在[验证记录](VALIDATION.md)。 |
| 本地候选 | 从干净提交 `baac8b4` 构建 beta.3；30 个应用文件、12 个维护内嵌条目、28 项构建输入、两份清单及相关摘要复核通过，不捆绑运行时。 |
| 虚拟机验证 | 旧自包含候选已完成部分安装、普通权限运行退出、重装与卸载；新的运行时补装与迁移流程需独立验收。 |
| 公开授权 | 项目源码与原创程序图标采用 [MIT 许可证](../LICENSE)；第三方内容保留各自声明，本轮跳过内置壁纸授权核查。 |
| 版本说明 | [beta.3 说明](releases/0.1.0-beta.3.md)记录实际产物与验收边界；[beta.2](releases/0.1.0-beta.2.md)与[beta.1](releases/0.1.0-beta.1.md)保留历史信息。 |

详细证据见[验证记录](VALIDATION.md)，待办见[发布前审查清单](PUBLICATION_CHECKLIST.md)。仅更新文档不会改变已有安装包；资源、声明或代码变化后需要重建候选。

历史安装器：`NebulaLauncher-0.1.0-beta.3-win-x64-setup.exe`，**4,484,566 字节（约 4.28 MiB）**。

SHA256：

```text
459cbe1fe3aa614cb8de227e4ad5f0a94bf7ce6039e27cbbe052b0ede0151d3c
```

来源为干净提交 `baac8b41d80121e773c78f5286e8f5acc00c6f2a`，`SourceDirty=false`、`SelfContained=false`；数值升级版本为 `0.1.0.3`，最低 x64 桌面运行时为 `10.0.14`。安装器未签名，`CleanMachineValidated=false`。后续纯文档提交仅记录结果，不改变安装包来源；本包尚未执行实际安装、升级、卸载或重新登录验收。

### beta.2 历史候选

已生成的旧安装器：`NebulaLauncher-0.1.0-beta.2-win-x64-setup.exe`，**4,481,974 字节（约 4.27 MiB）**。

SHA256：

```text
b405c168c275d68dfc0a474e14f1d0f1e620610c0ab8ebceb4c21630534f53a3
```

beta.2 来源为干净提交 `855653b73d2b33b5cd2e2062202ffd408b55cf0e`，`SourceDirty=false`、`SelfContained=false`。该旧候选未签名，`CleanMachineValidated=false`；后续文档提交记录结果，不改变其来源。历史产物及其实际检查范围保留在[验证记录](VALIDATION.md)，不能以旧包结果代替本次验证。

## 1. 固定源码与依赖

- 使用拟发行的已提交源码，工作树保持干净；记录提交号，不移动已有标签。
- 确认应用与维护工具版本一致，运行时版本、许可文本和锁文件一致。
- 按[依赖清单](DEPENDENCIES.md)重新执行漏洞检查，并单独复查运行时最低版本、下载元数据与安全补丁；普通 NuGet 包查询不覆盖系统共享运行时。
- 确认项目 [MIT LICENSE](../LICENSE) 随源码及应用分发，保留第三方声明与素材来源，复查拟公开的分支和标签。MIT 不扩展到提供的壁纸；当前壁纸存在旧历史，仅更换最新图片不代表旧历史已处理。

在项目根目录执行 Release 验证：

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File .\scripts\build.ps1 -Configuration Release -Verify
```

离线构建仅在 `work/nuget/feed` 已含全部所需包时追加 `-Offline`。自动化使用替身和隔离资源，不替代真实热键、输入法、锁定、翻转或焦点测试。

## 2. 构建安装候选

准备官方 **Inno Setup 7.1.0** 编译器，按实际路径执行：

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File .\scripts\build-installer.ps1 -CompilerPath "<ISCC.exe 完整路径>"
```

构建入口核对编译器签名、精确版本及输入文件，不自动下载编译器、运行安装器或发布。首次联网构建会把固定的微软运行时安装程序缓存到 `work/tools/dotnet-runtime/`，仅用于复核长度、SHA256、SHA512 和微软签名，不执行、不打包。已备齐本地 NuGet 包及该校验缓存时可加 `-Offline`。

安装流程的隔离检查：

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File .\scripts\check-installer-runtime.ps1 -RuntimeInstallerPath .\work\tools\dotnet-runtime\windowsdesktop-runtime-10.0.14-win-x64.exe
```

检查编译并运行原生策略替身，只读官方运行时文件、操作新建的模拟迁移目录，不安装运行时或启动器。

每次构建创建独立目录：

```text
outputs/releases/0.1.0-beta.5-win-x64/<时间戳-GUID>/
├─ application/                    应用文件与第三方声明（不含运行时）
├─ manifest.json                   应用来源、运行时与文件摘要
├─ maintenance/                    独立单文件维护工具
└─ installer/
   ├─ NebulaLauncher-0.1.0-beta.5-win-x64-setup.exe
   ├─ installer-manifest.json      安装器、维护工具及构建输入摘要
   └─ SHA256SUMS.txt               安装器与安装器清单的 SHA256
```

应用采用多文件发布，维护工具采用单文件发布；两者均依赖系统 x64 .NET 10 Desktop Runtime，最低 **10.0.14**，`LatestPatch` 允许更新的 10.0 补丁，不捆绑运行时。安装器在缺少兼容版本时联网下载微软官方运行时并校验摘要；已有兼容版本可离线安装。取消、下载失败、校验不符或补装失败时停止，不替换启动器文件，修复问题后可以重试。开发、应用发布与维护发布分别使用锁文件，不覆盖彼此依赖图。

安装界面使用标准浅色 Windows 向导及程序品牌图案，产物仍是 `.exe`，不是 MSI 数据库。日常 Debug / Release 构建继续依赖本机运行时，安装器的前置检查不影响开发启动方式。

## 3. 复核产物与测试

- 核对清单中的版本、源码提交、`SourceDirty=false`、x64 原生文件、`SelfContained=false`、共享运行时要求及固定下载摘要；不混入测试工具、脚本、个人配置、数据库或日志。
- 复核应用文件、维护工具、安装器以及清单之间的长度和 SHA256；`SHA256SUMS.txt` 只列安装器和安装器清单，应用文件摘要位于上一级 `manifest.json`。
- 保留完整候选目录供追溯，清单之间的相对路径保持原样；不要为方便下载而改写已经校验的清单。
- 从无预装 .NET 的 Windows 11 x64 干净快照验证最终候选：在线补装运行时、断网失败与重试、已有兼容运行时跳过下载、首次扫描、自选路径、自包含版本迁移、升级与失败恢复、取消权限确认、默认清理、选择保留及重装。
- 验证原用户普通权限运行和当前用户数据边界，补充导入快捷方式、自定义图标、共享目录与其他管理员账户样本。
- 在实机完成热键、输入法、代理、窗口切换、系统锁屏/睡眠恢复、多屏与混合 DPI 验收，并记录限制。
- 桌面组件需覆盖缺少预先初始化分层的新登录环境，并验证已有分层时不重复请求、桌面宿主变化后恢复；不能只在已由测试工具准备过的桌面上验收。另核对自启动实际程序路径，排除旧开发实例占用同一数据目录。

测试记录须对应实际候选的源码提交和摘要。同版本重装不能代替版本升级；界面比例模拟不能代替真实混合 DPI。只有覆盖完整定义的检查后才能更新验收状态，现有候选的 `CleanMachineValidated=false` 保持不变。

安装器当前未签名，应在版本说明中明确披露。文件摘要用于检查文件是否一致，不代替数字签名或来源认证。公开开源发行版的代码签名采用 **SignPath Foundation + GitHub Actions** 双阶段云端签名流水线（[.github/workflows/release-signpath.yml](../.github/workflows/release-signpath.yml) 与 [scripts/signpath-release.ps1](../scripts/signpath-release.ps1)），详见[代码签名策略与隐私声明](CODE_SIGNING_POLICY.md)。

## 4. 准备公开内容

完成授权与验收后，再准备以下内容：

- 审核后的源码分支、版本身份与项目 LICENSE；不要自动公开所有本地分支和旧标签。
- 安装器及其 SHA256，配套版本说明、第三方声明和已知限制。
- 如提供审计清单，保持候选原目录结构，使 `installer/installer-manifest.json` 对上一级应用清单的引用仍然有效；不要把全部清单平铺后声称原引用可用。
- 明确反馈入口和升级说明。当前没有自动更新，用户需要手动安装后续版本。

升级保留用户数据；卸载默认清除确认归属的启动器自有数据，并可选择保留。共享 .NET 运行时不会随启动器卸载；如果运行时之后被单独移除，应重新运行安装器修复后再启动或卸载。数据策略、权限和实现细节见[安装器方案](INSTALLER_PLAN.md)。

上传仓库、创建公开 Release 或推送标签属于实际发布步骤，应在最终源码、安装包和说明核对完成后执行。本文不表示这些动作已经发生。

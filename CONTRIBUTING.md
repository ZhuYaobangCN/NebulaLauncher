# 开发与贡献

修改前阅读 [README](README.md)、[需求文档](docs/REQUIREMENTS.md)和[架构文档](docs/ARCHITECTURE.md)，以现有交互与数据兼容性为基准。使用说明见[用户指南](docs/USER_GUIDE.md)。

## 环境与构建

- Windows 11；Windows 10 兼容性尚未实机验证。
- .NET SDK 10.0.300 或更新的 10.0 SDK，具体选择由 `global.json` 约束。
- 支持该 SDK 的 Visual Studio 或其他 C# 编辑器；首次还原需要访问 nuget.org。

在项目根目录执行完整开发检查：

```powershell
./scripts/build.ps1 -Verify
```

脚本按锁文件还原依赖、构建解决方案、运行回归测试和 `DesktopChecks`，并通过 Windows PowerShell 5.1 只读检查脚本编码与语法。仅构建默认 Debug，或完整检查 Release 配置：

```powershell
./scripts/build.ps1
./scripts/build.ps1 -Configuration Release -Verify
```

`Release` 是构建配置，当前脚本不生成安装器。`-Offline` 仅在 `work/nuget/feed` 已填充所需依赖时可用；不能将本机已有缓存视为新环境必然具备的条件。依赖版本集中在 `Directory.Packages.props`，传递依赖由各项目的 `packages.lock.json` 固定，更新依赖时同步检查锁文件。

安装器单独通过 `powershell -NoProfile -ExecutionPolicy Bypass -File .\scripts\build-installer.ps1 -CompilerPath "<Inno Setup 7.1.0 的 ISCC.exe 完整路径>"` 生成。使用官方签名编译器；该入口发布应用与维护工具、核对清单并编译安装器，不实际安装或上传。步骤与产物核对见[发行指南](docs/RELEASING.md)，权限和数据策略见[安装器方案](docs/INSTALLER_PLAN.md)。

PowerShell 脚本保存为带 BOM 的 UTF-8，以兼容 Windows PowerShell 5.1 的中文解析。可单独检查编码和语法：

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File .\scripts\check-scripts.ps1
```

## 运行与数据隔离

```powershell
./scripts/run.ps1 -Demo
./scripts/run.ps1 -DataDirectory ./work/local-profile
./scripts/run.ps1 -Configuration Release -CheckOnly
```

演示模式使用内存目录，不扫描真实应用或启动外部应用；屏幕翻转和临时锁定仍可作用于真实桌面，实际体验前先阅读对应功能文档。`-CheckOnly` 仅显示并检查启动目标，不运行程序。启动脚本核对源码提交标识及源文件时间，源码更新后需重新构建所选配置；测试新版前从托盘退出旧实例。

正常交互运行默认使用 `%LOCALAPPDATA%/NebulaLauncher/`。测试数据、构建缓存、截图和本地记录放在 `work/` 或 `outputs/`，不纳入源码。不要提交运行数据库、连接密钥、个人配置或机器专属路径。

## 模块与兼容性

- `Core` 保持纯模型与交互逻辑，不依赖 WPF、文件系统、SQLite 或 Win32；`Application` 只依赖 Core，定义用例和接口。
- Windows、Shell、数据库及原生接口实现在 `Infrastructure.Windows`，WPF 界面与服务组装位于 `App`。
- 扫描不得覆盖人工导入、名称、分类、布局、隐藏状态或应用规则。设置与自定义 JSON 保存应保留未知字段；结构变化需要版本化迁移和持久化回归验证。
- 使用平台接口与替身验证网络、输入法、屏幕翻转、锁定、窗口切换、自启动和任务栏行为，避免将平台或图像类型带入 Core 与 Application。

## 检查与变更说明

行为变更应附相关回归验证，代码、功能状态和文档保持一致。自动化不实际启动用户应用、修改代理、旋转桌面、锁定输入、切换输入法或固定任务栏；使用替身、隔离资源及隐藏窗口。WPF 检查不能替代真实多显示器、DPI、热键、焦点、驱动与动画体验，按[验证记录](docs/VALIDATION.md)区分已执行检查和待人工确认范围。

让每个改动聚焦一个可理解的目的，说明触发条件、修改后的行为、原因和实际检查结果。提交标题可使用 `type(scope): 具体变更`，例如 `feat(layout): 支持拖动分类并保存位置` 或 `fix(hotkey): 修复重复注册后无法呼出`；正文补充必要的实现和验证信息。不要写入未经执行的验证结果。

公开文档说明项目功能、构建方式和实际验证结果。项目源码与原创程序图标采用 [MIT 许可证](LICENSE)；分发相关内容时保留版权和许可文本。新增依赖、数据或素材时核对来源与许可，并维护[第三方声明](THIRD_PARTY_NOTICES.md)，不要将项目 MIT 许可扩展到第三方内容。发布准备见[路线图](docs/ROADMAP.md)。

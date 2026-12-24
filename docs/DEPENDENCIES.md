# 依赖与资源清单

依赖通告及发行运行时核对日期：2026-10-28；MoonSharp 新增核对：2026-10-24。清单基于七个项目的开发锁文件及独立应用/维护发布锁图和 NuGet 包元数据，包含直接与传递依赖。升级后应重新核对；这里不代替候选安装器的实际文件清单。

## 随应用构建使用的依赖

| 包 | 锁定版本 | 声明许可证 | 官方来源 |
| --- | --- | --- | --- |
| CommunityToolkit.Mvvm | 8.4.2 | MIT | [.NET Community Toolkit](https://github.com/CommunityToolkit/dotnet) |
| MoonSharp | 2.0.0 | BSD 三条款文本，保留上游附加署名 | [官方项目](https://www.moonsharp.org/)、[v2.0.0.0 许可](https://github.com/moonsharp-devs/moonsharp/blob/v2.0.0.0/LICENSE) |
| Microsoft.Data.Sqlite | 10.0.9 | MIT | [EF Core](https://github.com/dotnet/efcore) |
| Microsoft.Data.Sqlite.Core | 10.0.9 | MIT | [EF Core](https://github.com/dotnet/efcore) |
| SQLitePCLRaw.bundle_e_sqlite3 | 2.1.13 | Apache-2.0 | [SQLitePCL.raw](https://github.com/ericsink/SQLitePCL.raw) |
| SQLitePCLRaw.core | 2.1.13 | Apache-2.0 | [SQLitePCL.raw](https://github.com/ericsink/SQLitePCL.raw) |
| SQLitePCLRaw.provider.e_sqlite3 | 2.1.13 | Apache-2.0 | [SQLitePCL.raw](https://github.com/ericsink/SQLitePCL.raw) |
| SQLitePCLRaw.lib.e_sqlite3 | 2.1.13 | Apache-2.0（包声明）；SQLite 原生源码为公共领域 | [包信息](https://www.nuget.org/packages/SQLitePCLRaw.lib.e_sqlite3/2.1.13)、[SQLite](https://www.sqlite.org/copyright.html) |

许可全文、版权声明及取得位置见 [THIRD_PARTY_NOTICES](../THIRD_PARTY_NOTICES.md) 和 `licenses/`。SQLitePCLRaw 2.1.13 包缺少许可文件和源码 commit；现已核对官方提交 [`0873d14f6dcb3a8537444679468499ab9f5a782a`](https://github.com/ericsink/SQLitePCL.raw/commit/0873d14f6dcb3a8537444679468499ab9f5a782a) 的版本声明为 2.1.13，并原字节保留其 LICENSE 与 NOTICE。该记录确定许可来源，不证明 NuGet 二进制可由该提交复现。

SQLitePCLRaw 已由 2.1.11 升至 2.1.13，处理原生 SQLite 的 [GHSA-2m69-gcr7-jv3q / CVE-2025-6965](https://github.com/advisories/GHSA-2m69-gcr7-jv3q)，回归检查实际加载版本至少为 3.50.2。2026-10-28 联网 NuGet 漏洞复查覆盖七项目直接与传递包，没有当时通告命中；查询不覆盖系统共享运行时，也不代表以后不会出现漏洞。共享运行时按微软版本元数据另行复核，见下文。

可重新执行在线检查：

```powershell
dotnet list NebulaLauncher.slnx package --vulnerable --include-transitive --no-restore --source https://api.nuget.org/v3/index.json
```

MoonSharp 为纯托管 Lua 解释器，用于内置小组件；不需要另装 Lua 或 Rainmeter。旧 NuGet 包只提供许可 URL，许可全文已从官方 `v2.0.0.0` 标签原字节保存到 `licenses/MoonSharp-LICENSE.txt`，SHA-256 为 `0d42aedd4c41975a7c4e616703db9423c4bea0e5108e57e045809a2cb9fb386c`。开发、主应用发布与维护工具发布锁图均记录该依赖。当前宿主只加载内嵌脚本，限制可用模块并设置解释器指令预算；这不构成对任意第三方脚本的安全承诺，首版不提供外部脚本或 Rainmeter 皮肤导入。

## 开发与测试依赖

下列包仅在测试项目的锁文件中出现；应用发布时不应包含测试程序或这些测试依赖。

| 包 | 版本 | 许可证 / 核对状态 |
| --- | --- | --- |
| Microsoft.NET.Test.Sdk | 17.14.1 | MIT |
| Microsoft.CodeCoverage | 17.14.1 | MIT |
| Microsoft.TestPlatform.ObjectModel | 17.14.1 | MIT |
| Microsoft.TestPlatform.TestHost | 17.14.1 | MIT |
| Newtonsoft.Json | 13.0.3 | MIT |
| xunit | 2.9.3 | Apache-2.0 |
| xunit.analyzers | 1.18.0 | Apache-2.0 |
| xunit.assert | 2.9.3 | Apache-2.0 |
| xunit.core | 2.9.3 | Apache-2.0 |
| xunit.extensibility.core | 2.9.3 | Apache-2.0 |
| xunit.extensibility.execution | 2.9.3 | Apache-2.0 |
| xunit.runner.visualstudio | 3.1.4 | Apache-2.0 |
| xunit.abstractions | 2.0.3 | 旧包仅提供动态许可 URL，无 SPDX 声明或许可文件。官方 [abstractions 仓库](https://github.com/xunit/abstractions.xunit) 当前声明 Apache-2.0；尚未取得 2.0.3 对应版本的许可文本，分发测试工具前应补核。 |

测试工具来源为 [Microsoft VSTest](https://github.com/microsoft/vstest)、[Newtonsoft.Json](https://github.com/JamesNK/Newtonsoft.Json)、[xUnit](https://github.com/xunit/xunit)、[分析器](https://github.com/xunit/xunit.analyzers)与[Visual Studio runner](https://github.com/xunit/visualstudio.xunit)。表格中的许可证来自锁定包的元数据；最后一行单独保留未核实版本的问题。

## 数据、素材与运行时

- 首字拼音表由 Unicode 17.0.0 Unihan 生成，保留 Unicode License V3 全文，生成入口为 `scripts/generate-pinyin.ps1`。
- 程序图标使用项目矢量源和 `scripts/generate-app-icon.ps1` 生成，不依赖下载的软件图标包；与项目源码一起采用 [MIT 许可证](../LICENSE)。
- 应用扫描取得的图标、手动导入链接、自定义图片和代理配置属于用户运行数据，不随源码公开或分发。
- 内置壁纸暂仅保留在本地版本中，公开再分发授权待确认；本轮不核查该授权。项目 MIT 许可证与第三方依赖许可均不授予壁纸再分发权利，保留[来源说明](../THIRD_PARTY_NOTICES.md)。
- 日常构建继续使用本机 .NET Windows Desktop Runtime，开发启动方式不变。默认发行要求 x64 **10.0.14** 或更新的 10.0 补丁（`LatestPatch`）；主应用目录和单文件维护工具不包含共享框架。安装器检测并按需从微软下载桌面运行时，元数据和固定摘要见 [`dotnet-runtime.json`](../packaging/windows/dotnet-runtime.json)。候选清单记录运行环境要求、部署方式与全部发布文件摘要。共享运行时不会随启动器卸载。
- 当前 AppHost 的 MIT 许可及补充声明原字节取自官方 `Microsoft.NETCore.App.Host.win-x64` **10.0.14** 包，元数据指定 dotnet/dotnet commit `0427b9abbead3fa64c6655eb4290c537397131fa`。许可 SHA256 为 `d7a68596ab69b06f51ca278a6545148e4269a9381c26d597c13df5d88e08cf5b`，声明 SHA256 为 `6d15e10a101c6bfff2ab4429ed061bf76c456fc4b23ad6b03e0d0f8377148a21`；保留于 `licenses/AppHost-10.0.14-*`，与旧 10.0.13 文本相同，但分别记录精确核对来源。AppHost 与维护发布所用 ILLink **10.0.14** 包已通过 Microsoft 作者签名及 NuGet.org 存储库签名核验。
- 历史 .NET Core、Windows Desktop、WPF / WinForms 声明仍保留精确 10.0.13 来源及源码 commit `4099f83977f4d29604a9aeb971fb0a7bc1d5f699`。来源见[第三方声明](../THIRD_PARTY_NOTICES.md)。声明全文可能提及上游其他组件，不据此声称它们都包含在当前候选包内。
- 2026-10-28 核对的[微软版本元数据](https://builds.dotnet.microsoft.com/dotnet/release-metadata/10.0/releases.json)将 **2026-10-25 发布的 10.0.14** 标记为最新安全修订。发行最低版本同步更新为 10.0.14，下载程序已核对官方 SHA512、本地 SHA256、长度及有效微软签名，仅缓存复核、未执行或打包；`LatestPatch` 可使用本机更新的 10.0 补丁。后续仍须复核最低版本与下载元数据，旧候选清单和验证记录不改称新版本已验收。

## 安装器构建工具

| 工具 / 组件 | 版本 | 许可与来源 |
| --- | --- | --- |
| Inno Setup 编译器及生成的安装/卸载 stub | 7.1.0 | 上游 Inno Setup License，版权 Jordan Russell、Martijn Laan；[精确源码许可](https://github.com/jrsoftware/issrc/blob/is-7_1_0/license.txt)、[官方项目](https://jrsoftware.org/isinfo.php)，原文保存在 `licenses/InnoSetup-7.1.0-LICENSE.txt`。 |

Inno Setup 使用自己的许可条件，不归入 MIT，也不决定本项目的许可证。构建脚本要求官方签名的 7.1.0 编译器，签名者为 Pyrsys B.V.；该签名身份与许可原文的版权人分别记录。编译器不进入应用文件夹，生成安装器携带其安装/卸载代码；原文声明随安装文件保留。

Maintenance 单文件发布使用 `packages.maintenance.lock.json`，与普通 `packages.lock.json` 和主应用 `packages.release.lock.json` 隔离。其 SDK 工具依赖 `Microsoft.NET.ILLink.Tasks` 不等于应用运行依赖，测试工具不进入安装包；维护工具不捆绑 .NET，AppHost 许可及历史运行时声明保留。安装器清单记录工具签名、版本、输入和输出摘要。旧自包含候选的部分虚拟机记录不覆盖新的运行时补装流程，详见[验证记录](VALIDATION.md)。

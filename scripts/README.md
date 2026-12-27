# 构建与维护脚本

日常在 VS Code 的 **终端 → 运行任务** 选择 **TractorTool：发布软件** 或 **TractorTool：发布单个插件**。菜单配置见 [tasks.json](../.vscode/tasks.json)，具体操作和运行环境见 [项目首页](../README.md#构建分发包)。

这些脚本在开发电脑上构建或维护项目；本地“发布”是生成文件，不会自动上传 GitHub。

## 每个脚本做什么

| 脚本 | 用途与结果 | 什么时候使用 |
| --- | --- | --- |
| [Build-Distribution.ps1](Build-Distribution.ps1) | **发布软件**，自动识别插件、构建宿主和独立插件、收集许可、生成并校验 ZIP 与元数据，可同时生成安装包 | VS Code 菜单和 CI 共用 |
| [Get-DistributionPlugins.ps1](Get-DistributionPlugins.ps1) | 扫描 Plugins 一级子目录，整包预检所有工程，单选只返回所选工程路径 | 软件和单插件发布共用 |
| [Read-PluginManifest.ps1](Read-PluginManifest.ps1) | 读取文件或 ZIP 条目，预检清单身份、入口、协议版本和依赖声明 | 随包发现、独立构建和分发校验共用 |
| [PluginPackagePolicy.ps1](PluginPackagePolicy.ps1) | 核对共享 SDK、ZIP 条目和插件载荷 | 单插件和整包静态验包共用，无需单独运行 |
| [DistributionFiles.ps1](DistributionFiles.ps1) | 处理输出路径、比较文件清单、生成 SHA256SUMS | 发布与宿主隔离检查共用，无需单独运行 |
| [Build-Installer.ps1](Build-Installer.ps1) | 把**已有且校验通过的分发 ZIP**编译成 setup.exe，附带 installer.json 来源信息及 SHA256SUMS；不运行生成的安装器 | 完整发布时自动调用；也可对已有 ZIP 单独生成安装包，无需重编宿主 |
| [Build-Plugin.ps1](Build-Plugin.ps1) | 交互选择或指定工程，引用发布 SDK 构建插件，收集许可并生成 ZIP 和 .sha256 | 单插件发布、完整分发及宿主验证共用 |
| [Export-DependencyNotices.ps1](Export-DependencyNotices.ps1) | 根据宿主实际还原/发布依赖，收集第三方许可原文、NuGet 元数据和 dependencies.json；材料缺失则失败 | 完整分发自动调用，平时不用单独运行 |
| [Generate-AppIcon.ps1](Generate-AppIcon.ps1) | 把 Artwork 中的图标母版导出为 PNG 和多尺寸 ICO，默认重写 TractorTool/Assets 中对应资源 | 更换应用图标后手动运行；普通构建直接使用已入库的图标，详见 [图标说明](../Artwork/README.md) |
| [Get-InnoCompiler.ps1](Get-InnoCompiler.ps1) | 下载固定版本的 Inno Setup，校验 SHA256 和签名，以便携方式展开编译器，返回 ISCC.exe 路径 | 需要安装包时准备构建工具；VS Code 安装包选项和 CI 自动调用，ZIP 模式不需要 |
| [Publish-Host.ps1](Publish-Host.ps1) | **只发布宿主**，默认生成 Release / win-x64 自包含目录，含公开 SDK；不编译或装入正式插件，也不生成 ZIP/安装包 | 完整分发内部调用；单独准备插件开发用的宿主 SDK 时也可使用 |
| [Verify-Distribution.ps1](Verify-Distribution.ps1) | **只检查产物文件**：SHA256、ZIP 路径和内容、清单、版本、整包与独立插件一致性，以及安装包来源；不加载插件或启动应用 | 打包末尾自动调用，也可对已有 assets 再校验；通过不代表软件功能正常 |
| [Verify-PluginHost.ps1](Verify-PluginHost.ps1) | **会编译并运行检查程序**：核心检查、独立机制插件构建/加载、Headless 集成检查、宿主文件哈希比对；生成隔离证据目录 | 验证宿主与插件机制时使用，不属于日常打包步骤；不代替真实 Windows UI、视频或 GPU 验收 |

## 它们如何配合

Build-Distribution 串联 Publish-Host、Export-DependencyNotices、Build-Plugin 和 Verify-Distribution。选择安装包时，它自动调用 Get-InnoCompiler 准备编译器，交给 Build-Installer 从已校验的 ZIP 构建安装包，合并产物后再校验整套文件。

Generate-AppIcon 和 Verify-PluginHost 是独立的维护、验证入口，不在这条打包流程里。

GitHub Actions 在 PR、`main`/`Dev` 推送及版本标签上先运行 Verify-PluginHost，检查通过后才打包；发布标签仍须通过产物校验后才公开 Release。该入口只构建框架、检查工程和独立机制插件，输出 Core/离屏集成日志，不替代真实窗口验收。

## 源码与 SDK 验证

普通 `dotnet build` 只编译，不执行检查。[集成检查工程](../tests/TractorTool.IntegrationChecks/TractorTool.IntegrationChecks.csproj)未设置 `HostSdkDir` 时引用当前源码工程；设置后只引用该目录中的宿主、Core、Contracts 和 UI DLL，缺少文件会失败，不回退到源码。框架改动后，应重新发布对应源码的宿主，再以其 SDK 构建检查和机制插件；旧产物不能用来验证新源码。

Verify-PluginHost 按此顺序构建并运行 Core 检查、发布宿主、独立打包机制插件、编译并运行离屏集成检查，最后比较宿主文件哈希。当前检查源码覆盖的入口包括：

- [PackageChecks](../tests/TractorTool.Checks/PackageChecks.cs) 与 [PluginManagementChecks](../tests/TractorTool.Checks/PluginManagementChecks.cs)：来源快照、清理时引用变化、插件加载结果与数据重置恢复。
- [HostFailureChecks](../tests/TractorTool.IntegrationChecks/HostFailureChecks.cs) 与 [PackageCategoryChecks](../tests/TractorTool.IntegrationChecks/PackageCategoryChecks.cs)：启动恢复顺序、加载失败记录及来源输入反馈。

这些是检查入口，不表示当前源码已通过。实际执行范围与结果仅记录在[自动检查台账](../Docs/DEVELOPMENT.md#automated-checks)；当前可用产物见[本地产物](../Docs/DEVELOPMENT.md#local-artifacts)，旧证据保留在对应历史记录中。

## 随包插件自动识别

发布扫描 `Plugins` 的一级子目录，带 `plugin.json` 且同目录恰有一个 `.csproj` 即为随包插件，按目录名排序；工程和目录名称不限，ID 与版本读取插件清单。增删插件工程即可改变随包范围，无需额外名单。无清单的辅助目录不参与；不递归扫描 `bin/obj`、嵌套工程或仓库 `tests`。没有插件时只分发宿主。实验/测试插件应留在 `tests`，放入上述正式目录会自动随包发布。

整包预检拒绝清单同目录缺少工程或存在多个工程、链接路径、重复 ID 和无效身份。插件构建前后身份必须一致。`release.json.plugins` 保存本次实际组包名单，ZIP 校验和安装器使用该快照，不回读当前源码目录。宿主文件新增、删除或内容变化都会中止分发。计划安装的 `Plugins/` 文件逐个与独立 ZIP 对账，拒绝重复记录和未登记的插件文件。

## 输出文件在哪里

Build-Distribution 默认输出到新的 `artifacts/local-publish-日期时间-随机后缀/distribution` 目录。

```text
分发输出目录/
├─ assets/    最终产物：宿主 ZIP、插件 ZIP、版本信息、校验文件；可选 setup.exe
├─ layout/    含正式插件的完整宿主目录，也是宿主 ZIP 的组包来源
└─ work/      plugins/ 为各插件的中间产物，inno/ 和 installer/ 仅在需要时创建
```

要分发时看 **assets**。单独运行 Build-Plugin，在输出目录得到 `files/`、插件 ZIP 与 `.sha256`。Verify-PluginHost 的日志、隔离宿主和前后哈希位于 `artifacts/plugin-host-*`。编译器和中间文件不会进入发布包。

## 参数与边界

- **Kind**　Build-Distribution 默认只生成 ZIP 分发。`-Kind installer` 同时生成安装包，自动下载并验证指定版本的 Inno Setup。已有编译器可传 `-CompilerPath` 跳过下载，单独传此参数仍会生成安装包，不能和 `-Kind zip` 同用。
- **Output**　Build-Distribution、Build-Installer、Get-InnoCompiler 要求目录尚不存在，Publish-Host、Build-Plugin 要求新目录或空目录。不要使用已有安装目录。
- **SelectPlugin / Project**　二选一。前者从终端按编号选择，直接回车取消。后者直接指定仓内或仓外 `.csproj`。单选列表遇到坏清单时显示目录名，选中后才完整预检该插件。
- **HostSdkDir**　可指定已有发布宿主，包含公开 SDK DLL、`TractorTool.deps.json` 和 `TractorTool.runtimeconfig.json`。省略时从当前源码发布到本次 `host/`。Build-Plugin 省略 Output 时自动使用本次 `plugin/`。
- **AssetsDir / CompilerPath**：已有分发的 `assets` 目录 / Inno Setup 的 `ISCC.exe` 文件路径。
- **ExpectedTag / ExpectedCommit**：Verify-Distribution 的可选 Release 身份校验；两项须同时提供，要求标签等于 `v` 加构建版本、源码提交相同、工作区干净，且包含安装器。普通本地包校验不要求这两项。
- 分发使用 PowerShell 7.4+ 和 [global.json](../global.json) 指定的 .NET SDK。宿主版本默认来自 [Directory.Build.props](../Directory.Build.props)，插件版本来自各自 plugin.json；菜单不用每次填写版本。

### 插件打包的现有适用范围

**项目许可**　仓库 [LICENSE](../LICENSE) 和 [TractorTool-SOURCE.txt](../TractorTool-SOURCE.txt) 分别以 `TractorTool-LICENSE.txt` 和 `TractorTool-SOURCE.txt` 交付。宿主工程直接复制到发布目录。Build-Plugin 只给本仓库 `Plugins` 一级子目录中的官方工程添加这两份文件，仓外插件使用自己的许可。单插件 ZIP 无需依赖宿主目录即可查阅许可和源码说明。

新分发在 `release.json` 写入 `projectLicense: MPL-2.0`。验包核对 Mozilla 许可原文的 SHA256 和源码获取地址，并通过文件清单比对宿主、内置插件与独立 ZIP 的材料。安装器沿用同一套文件。旧分发未声明该字段时仍按历史规则验包。

Build-Plugin 从目标宿主的 `TractorTool.deps.json` 读取 Avalonia 版本，核对清单及实际 NuGet 还原版本。1.1.0 SDK 在 `TractorTool.runtimeconfig.json` 中记录本次构建提供的程序集，打包按该清单排除共享副本。以旧 SDK 为目标时沿用原有的 `Avalonia.*` 限制。仓外插件可使用自己的 NuGet 配置。

Build-Plugin 不要求 CommunityToolkit.Mvvm。仅在输出实际包含该 DLL 时，从唯一还原版本复制许可和第三方通知；元数据或原文缺失仍拒绝打包。插件自备 `Licenses/` 始终保留，其他私有 NuGet/原生库的许可由插件作者维护，脚本不声称自动收集全部许可。宿主依赖许可由 Export-DependencyNotices 负责。Verify-PluginHost 使用不依赖 MVVM 的 IndependentPlugin 走同一个打包入口，再验证宿主装载。

[Read-PluginManifest](Read-PluginManifest.ps1) 限制清单解码前的字节数，检查重复字段、身份、入口路径、协议与依赖能力、依赖版本和重复 RID。完整分发要求支持 `windows` 或 `win-x64`。单插件以发布 SDK 的 RID 为准，缺省为 `win-x64`。

收集许可后检查实际插件 ZIP，通过才生成正式文件名和摘要。根目录必须包含大小写准确的 `plugin.json`，声明的入口 DLL 必须位于包内对应路径。插件 ZIP 最多 5000 项，压缩包和展开总量各不超过 256 MiB，路径最多 240 字符、32 段。整包本身不受插件配额限制。静态预检不加载代码，完整下载资料、程序集元数据和运行兼容性仍由宿主检查。

脚本可独立运行，无需加载 Core。[分发夹具](../tests/DistributionPluginsChecks.ps1) 与 [Core 检查](../tests/TractorTool.Checks/PluginManagementChecks.cs) 复用同一份清单验证编码、大小和身份边界。升级 API 时同步核对[宿主兼容规则](../TractorTool.Core/Plugins/PluginManifest.cs)，分发夹具从 Contracts 和 UI 源码核对两个版本上限。

语言环境还会核对项目和锁文件的路径及摘要。对声明相应语言环境的插件，Build-Plugin 与 Verify-Distribution 拒绝携带对应的已安装解释器、包管理器或 node_modules。这些文件检查不下载或执行 Python/Node 环境，接入规则见[插件依赖分类](../Docs/PLUGIN_DEVELOPMENT.md#dependency-kinds)。

`HostSdkDir` 只切换公开 SDK 的引用来源，插件私有项目与 NuGet 依赖仍正常构建。`files/`、宿主完整 `layout/` 和 `assets/` 是不同产物层级，不能把日常源码模式的 bin 当作独立插件包；依赖归属见[插件规范](../Docs/PLUGIN_DEVELOPMENT.md#dependency-kinds)。

命令示例集中在 [开发入口](../Docs/DEVELOPMENT.md#workflow) 与 [独立插件打包](../Docs/PLUGIN_DEVELOPMENT.md#6-开发构建与安装验证)。本页只解释脚本，当前实现和验收结果统一看 [开发台账](../Docs/DEVELOPMENT.md#current-status)。

[GitHub 工作流](../.github/workflows/distribution.yml) 的构建作业使用只读权限。`v*` 标签 push 触发独立的发布作业，以内置 GITHUB_TOKEN 下载本次构建的附件，调用 Verify-Distribution 核对标签和源码提交，再通过 GitHub CLI 上传附件并公开 Release。操作及失败恢复见 [GitHub Release](../README.md#github-release)。

[ReleaseMetadataChecks.ps1](../tests/ReleaseMetadataChecks.ps1) 是只读静态回归入口：对已完成的干净分发目录验证正常身份，并断言错误标签、错误/缺失提交被拒绝。它不启动软件或安装器，当前执行状态见开发台账。

[DistributionPluginsChecks.ps1](../tests/DistributionPluginsChecks.ps1) 使用临时工程元数据和 ZIP 验证插件发现、清单身份和包内容，包括项目许可缺失或损坏、多个插件共享外部工具声明、无关插件的同名私有文件、改名归档和共享程序集副本。该检查在 CI 的分发构建之前运行。

<p align="center">
  <img src="TractorTool/Assets/tractortool.png" width="96" height="96" alt="TractorTool 图标">
</p>

<h1 align="center">TractorTool</h1>

<p align="center">插件驱动的桌面工具箱，让工具各司其职。</p>
<p align="center">Windows 优先 · .NET 10 · Avalonia · MVVM · <a href="LICENSE">MPL-2.0</a></p>

[框架能力](#框架能力) · [开始使用](#开始使用) · [从源码开发](#从源码开发) · [框架结构](#设计与结构) · [插件开发](Docs/PLUGIN_DEVELOPMENT.md) · [项目文档](Docs/README.md)

TractorTool 将工具业务放在独立插件中，由精干的宿主统一提供导航、主题、设置、日志、后台任务和外部依赖管理。新增符合现有协议的工具，可以独立编译和安装，无需改动宿主。

> **Windows x64** · [下载最新正式版](https://github.com/AfterDuang/TractorTool/releases/latest)（自包含 ZIP、用户级安装器和独立插件包） · [构建与验收记录](Docs/DEVELOPMENT.md#current-status)

2.0.0 纳入 DLL 运行库、uv/Python 和 pnpm/Node 环境、上游归档组合安装及插件历史版本清理。发布附件由版本标签工作流生成；接口与验收状态见[外部依赖扩展](Docs/DEVELOPMENT.md#dependency-extension-plan)。

## 框架能力

| 能力 | 使用方式 |
| --- | --- |
| 插件管理 | 本地 ZIP 安装/更新、启停、卸载、回退与历史版本清理；变更在退出并重启后生效 |
| 外部依赖 | GitHub 工具包、上游 ZIP/wheel 原生运行库、uv/Python 与 pnpm/Node 锁定环境；统一确认、校验、复用和占用保护 |
| 后台任务 | 切换页面、隐藏到托盘后继续；在“日志 → 任务进度”查看状态与取消 |
| 运行记录 | INFO / WARNING / ERROR 分级高亮，搜索筛选、底部跟随、未读错误提醒 |
| 外观与设置 | 浅色、深色、跟随系统和主题色；软件设置与插件设置分开组织 |
| 数据管理 | 可自定义数据目录，重启迁移并安全清理旧业务数据；插件程序留在软件目录 |

插件面向可信开发者，运行于宿主进程内；当前不提供不可信插件沙箱或在线插件商店。各工具的使用与业务说明见[插件文档目录](Docs/Plugins)。

外部依赖在首次使用时由用户确认准备，无需预装系统 Python、Node 或修改系统 `PATH`。“设置 → 软件设置 → 外部依赖”提供 **Packages / 依赖来源**，按工具、DLL、Python、Node 分类管理。语言环境使用插件提供的项目与锁文件，当前不开放源码构建、安装脚本或私有源认证。接入规则见[依赖分类](Docs/PLUGIN_DEVELOPMENT.md#dependency-kinds)。

## 开始使用

当前目标平台是 **Windows x64**。发布包采用自包含布局，使用时无需另装 .NET SDK；Linux、macOS 暂不提供发布包。

本地构建和 GitHub Actions 使用同一套分发脚本，生成以下文件。

| 文件 | 用途 |
| --- | --- |
| `TractorTool-<版本>-win-x64-setup.exe` | 用户级安装版，默认安装到 `%LOCALAPPDATA%\Programs\TractorTool` |
| `TractorTool-<版本>-win-x64.zip` | 解压到可写的新目录，运行其中的 `TractorTool.exe` |
| `TractorTool.<插件名>-<版本>.zip` | 单独安装或更新插件 |
| `SHA256SUMS` | 核对发布文件的 SHA256；不等同于发布者签名 |

新构建的宿主、安装器安装目录和每个官方插件 ZIP 都包含 `TractorTool-LICENSE.txt` 与 `TractorTool-SOURCE.txt`。获取对应源码时，请在下载该附件的 Release 中选择 **Source code (zip)**。插件版本与软件版本独立。

**关闭窗口会隐藏到托盘。** 要重启、安装升级或卸载，请从托盘菜单或“设置 → 通用设置 → 关于软件”显式退出。

安装版升级保留已有插件和管理状态，卸载保留插件及应用数据。ZIP 应解压到新目录，不直接覆盖旧安装；安装器不接管自行解压的目录。

升级到 2.0.0 时，先升级宿主，再从本版 Release 下载需要更新或新增的插件 ZIP，在插件管理页安装并重启。插件独立定版，不要求与宿主版本相同；已安装同版本正式包可继续使用。若要替换同版或更高版本的开发包，请先卸载该插件并重启，再安装正式包。卸载时可保留插件数据。

### 依赖来源怎么用

来源记录可用的下载入口，具体版本与下载资料由插件声明，TractorTool 不维护自有包源。默认提供 GitHub、PyPI、npm，也可添加公开兼容来源或 HTTPS 文件目录；如果插件声明的来源尚未配置，准备依赖时会提示先到“依赖来源”添加。

来源列表不是镜像优先级：新增来源不会自动替换插件声明、在不同来源间回退、改写锁文件或升级版本。移除来源也不会删除已安装内容；已安装且校验通过的依赖可离线复用，重新安装或修复时仍须配置对应来源。

### 数据放在哪里

| 内容 | 默认位置 |
| --- | --- |
| 插件程序及私有依赖 | `<软件目录>/Plugins/<PluginId>/<Version>` |
| 配置、插件数据、日志和下载的依赖 | `%LOCALAPPDATA%\TractorTool` |

ZIP 版也使用上述数据目录。数据迁移不移动插件程序；卸载插件不删除下载的依赖包，可在“设置 → 软件设置 → 外部依赖”清理未引用且未在使用的包。

插件页“清理历史版本”先预览具体版本，确认后重启清理旧程序并解除对应回退记录；数据、恢复快照和下载依赖保留。已手动删除的旧回退目录也可通过此入口处理，之后再到 Packages 清理无引用的旧依赖。

当前开发版中，同一插件升级或回退时，环境 ID、项目文件、锁文件、来源、平台和工具链不变就能复用已校验的 Python 或 Node 环境。若旧版宿主已安装多份相同环境，Packages 会显示各版本正在引用哪一份。其余副本可在无引用、无占用后手动清理。

下载内容与插件业务数据分开：工具沿用 `Packages/<包标识>`，DLL、Python、Node 分别位于 `Packages/DLL`、`Packages/uv`、`Packages/Node`。语言缓存位于数据根的 `Cache/uv`、`Cache/Node`；迁移时按原锁在新位置重建环境，验证成功后再切换。

迁移成功后清理旧业务数据，默认位置保留启动定位信息。确认自定义数据目录已删除且没有未完成迁移时，下次启动在默认位置重新初始化；权限或磁盘故障不会触发重置。迁移或重置在提交新位置后中断，会先完成恢复，再启动插件；失败时保留恢复记录并提示问题。完整规则见[数据与持久化](Docs/TractorTool.md#7-数据与持久化)。

## 从源码开发

使用 Windows、VS Code 和仓库 [global.json](global.json) 指定的 .NET SDK，配合 C# Dev Kit（`ms-dotnettools.csdevkit`）与 Avalonia 扩展。运行分发脚本还需要 **PowerShell 7.4 或更新版本**。

1. 用 VS Code 打开仓库根目录，加载 `TractorTool.slnx`。
2. 完成依赖还原和构建。
3. 在“运行和调试”中选择已有的 **Avalonia: TractorTool**，按 **F5**。

在仓库根目录也可使用以下命令构建：

```powershell
dotnet restore ./TractorTool.slnx
dotnet build ./TractorTool.slnx -c Debug -m:1 -nr:false
```

普通构建和 F5 **不会自动安装插件**。插件打包与安装见[插件开发规范](Docs/PLUGIN_DEVELOPMENT.md#6-开发构建与安装验证)，完整分发使用下方入口。

### 构建分发包

在 VS Code 的 **终端 → 运行任务** 中选择本地发布方式。

- **TractorTool：发布软件** 选择 ZIP 或 ZIP＋Windows 安装包，产物在 `distribution/assets/`。安装包模式会下载并校验 Inno Setup 构建工具。
- **TractorTool：发布单个插件** 在终端输入插件编号，直接回车可取消。任务从当前源码发布纯宿主 SDK，仅构建选定插件，在 `plugin/` 生成 ZIP 和 SHA256 校验文件。

每次使用新的 `artifacts/local-publish-日期时间-随机后缀/`，终端显示完整路径。任务不会安装、启动或上传软件。

在仓库根目录也可以直接执行以下命令。省略 `-Output` 会为本次发布新建目录。

```powershell
# 选择一个仓内插件
./scripts/Build-Plugin.ps1 -SelectPlugin

# 完整 ZIP 分发，指定尚不存在的输出目录
./scripts/Build-Distribution.ps1 -Output ./artifacts/local-distribution

# 完整 ZIP 分发并生成 Windows 安装包
./scripts/Build-Distribution.ps1 -Kind installer

# 只校验产物，不启动软件
./scripts/Verify-Distribution.ps1 -AssetsDir ./artifacts/local-distribution/assets
```

`assets` 存放打包产物，`layout` 存放运行目录。本地与 [GitHub Actions](.github/workflows/distribution.yml) 共用脚本；参数和安装器说明见 [scripts 使用说明](scripts/README.md)。

发布自动识别 `Plugins` 一级子目录中带 `plugin.json` 的插件工程，无需维护额外名单；各插件 ID 与版本读取自己的清单，产物名单记录在 `release.json.plugins`。目录规则见[脚本说明](scripts/README.md#随包插件自动识别)。

### GitHub Release

推送与产品版本匹配的标签（如 `v2.0.0`）即授权公开发布。工作流在干净检出中构建并校验安装器、ZIP、校验和及源码提交，附件上传完成后自动公开 Release。GitHub 为正式版选择 `Latest`，带后缀的标签（如 `v2.1.0-rc.1`）发布为预发行版。普通分支构建、PR 和手动运行仅上传 Actions 产物。

若上传中断，先在 Releases 核对同标签记录及附件。已公开且附件完整即为发布成功；若留下本次失败的草稿，删除该草稿并保留 Git 标签，然后重跑失败的 `publish-release` 作业。

测试时可用 `--profile-root <绝对路径>` 隔离配置和数据；默认 F5 未使用该参数。方法与验收要求见[开发入口](Docs/DEVELOPMENT.md#workflow)。

## 设计与结构

**框架负责连接、管理和统一交互，插件负责业务。** 公共能力按真实需求演进，不为尚未出现的场景预建复杂平台。

下面列出当前源码的主要目录与入口，省略生成文件和插件业务细节；正式发布范围与当前源码的验证状态见[开发台账](Docs/DEVELOPMENT.md#current-status)，未发布改动不代表正式包已有能力。

```text
TractorTool/
├─ TractorTool/                                宿主应用：组装服务与桌面交互
│  ├─ Program.cs                               进程入口、启动参数与 Avalonia 初始化
│  ├─ App.axaml / App.axaml.cs                 应用资源、启动/迁移与服务组装
│  ├─ App.Shutdown.cs                          显式退出、系统退出与共享清理协调
│  ├─ Views/                                   主窗口、主页、插件、设置、日志与任务界面
│  ├─ ViewModels/                              导航、页面状态和用户操作协调
│  ├─ Services/                                插件启动、托盘、主题、页面注册、图标缓存与宿主对话框
│  │  └─ PluginStartup.cs                      应用待处理变更、重建引用、发布就绪插件并记录结果
│  ├─ Platform/                                Windows 进程、安装互斥、窗口恢复及会话退出适配
│  ├─ Styles/                                  宿主窗口与导航样式
│  └─ Assets/                                  应用与内置导航图标
├─ TractorTool.Contracts/                      与界面无关的公开插件协议
│  ├─ PluginContracts.cs                       生命周期、路径、设置与日志契约
│  ├─ Packages/                                外部依赖申请、状态和租约接口
│  ├─ Processes/                               工具进程请求与结果接口
│  └─ Tasks/                                   有限任务、进度与取消接口
├─ TractorTool.Core/                           宿主公共服务实现
│  ├─ Plugins/                                 插件发现、装载与管理
│  │  ├─ PluginDiscovery.cs                    扫描目录、校验清单并生成只读目录列表
│  │  ├─ PluginPreparation.cs                  校验插件文件、加载入口类型和准备环境声明
│  │  ├─ PluginHost.cs                         协调异步初始化、串行注册与停止清理
│  │  ├─ PluginManifest.cs                     统一读取目录与 ZIP 清单，校验声明和 SDK 兼容性
│  │  ├─ PluginFiles.cs                        校验 ZIP、暂存插件文件并检查入口程序集
│  │  ├─ PluginPackageReferences.cs            发现完成后重建当前、待装和回退版本的依赖引用
│  │  ├─ PluginManager.cs                      维护重启变更、按批保存加载结果并通知订阅者
│  │  ├─ PluginInstallation.cs                 版本激活、卸载及历史清理的目录归属核对
│  │  ├─ PluginHistoryCleanup.cs               预览历史版本并提交清理请求
│  │  └─ PluginRecoverySnapshots.cs            插件数据备份、回退和迁移时的快照校验
│  ├─ Packages/                                工具、原生运行库与语言环境
│  │  ├─ ExternalPackageService.cs             安装操作、租约、取消与关闭
│  │  ├─ PackageManagement.cs                  插件引用、依赖列表与共享安装确认
│  │  ├─ PackageSources.cs                     解析插件声明并选取下载来源
│  │  ├─ DependencySourceCatalog.cs            来源配置、校验与准入
│  │  ├─ PackageInstaller.cs                   下载、校验、解压并准备安装内容
│  │  ├─ PackageStorage.cs                     目录归属、安装提交与中断恢复
│  │  ├─ PackageReceipt.cs                     安装收据、兼容性与内容校验
│  │  ├─ Environments/                         Python 和 Node 共用逻辑
│  │  │  ├─ ManagedEnvironmentService.cs       共享请求、环境占用与维护资格
│  │  │  ├─ ManagedEnvironmentCache.cs         协调下载缓存清理和环境占用
│  │  │  ├─ EnvironmentInstaller.cs            新环境的准备、校验、发布与失败清理
│  │  │  ├─ EnvironmentStorage.cs              目录归属、环境记录与文件完整性
│  │  │  └─ ManagedEnvironmentMigration.cs     迁移时核对并重建单个环境
│  │  ├─ Python/                               uv/CPython 固定工具链与按锁安装
│  │  └─ Node/                                 Node/pnpm 固定工具链与按锁安装
│  ├─ Processes/                               进程执行协调、输出与取消处理
│  ├─ Tasks/                                   批次持久化、进度快照、取消和退出等待
│  ├─ Storage/                                 数据路径、JSON 存储、实例锁与数据迁移
│  │  ├─ DataRootMigration.cs                  迁移请求、启动恢复与数据根切换
│  │  ├─ MigrationTarget.cs                    目标归属、迁移标记和清单持久化
│  │  ├─ MigrationFiles.cs                     清点数据根或指定子树、复制文件和校验摘要
│  │  ├─ LanguageEnvironmentDataMigration.cs   在目标路径重建语言环境、逐个记录进度和复验
│  │  └─ MigrationSourceCleanup.cs             切换后复验目标并按清单清理旧数据
│  └─ Logging/                                 日志事件、内存记录与文件滚动保留
├─ TractorTool.UI/                             宿主与插件共用的 Avalonia UI SDK
│  ├─ PluginUi.cs                              页面/设置注册、图标及页面生命周期接口
│  ├─ PluginTray.cs                            插件托盘菜单接口
│  ├─ Controls/                                PageHost、SettingRow、ToolIcon
│  ├─ Styles/                                  共享控件样式、主题资源与动效样式
│  └─ Motion.cs                                统一动效偏好与控件适配
├─ Plugins/                                    独立工具插件源码，不属于框架业务
├─ tests/                                      核心、插件、UI 检查与独立装载夹具
├─ scripts/                                    构建、发布、插件打包与产物校验
│  ├─ Build-Distribution.ps1                   软件发布入口，默认 ZIP，可同时生成安装器
│  ├─ Build-Plugin.ps1                         单插件发布入口，可交互选择或指定工程
│  ├─ Read-PluginManifest.ps1                  随包发现、独立打包和 ZIP 校验共用的清单预检
│  ├─ PluginPackagePolicy.ps1                  共享 SDK 规则与插件 ZIP 静态校验
│  └─ DistributionFiles.ps1                    发布目录、文件清单和校验值
├─ packaging/                                  安装器、分发说明与许可资料
├─ .github/workflows/                          调用统一脚本的 CI 与标签发布流程
├─ Docs/                                       需求、架构、接入规范与开发验收文档
├─ LICENSE                                     MPL-2.0 许可全文
├─ TractorTool-SOURCE.txt                      自有代码许可范围与对应源码获取方式
├─ TractorTool.slnx                            解决方案与工程分组
├─ Directory.Build.props                       公共构建属性与默认产品版本
├─ Directory.Packages.props                    框架 NuGet 包版本与 Avalonia 编译基线
└─ global.json                                 固定开发和 CI 使用的 .NET SDK
```

项目依赖方向为：宿主应用使用 Core 和 UI，Core 与 UI 依赖 Contracts；插件只引用公开 Contracts/UI 和自己的私有依赖。宿主不静态引用具体插件，Core 不依赖 Avalonia 或工具业务。页面、有限任务和常驻服务分别管理生命周期。

### 阅读与修改入口

当前开发版在后台准备插件文件。已就绪的工具可以先打开，导航按发现顺序排列。所有插件初始化结束后，才开放安装、更新等管理操作。

先从 [Program.cs](TractorTool/Program.cs) → [App.axaml.cs](TractorTool/App.axaml.cs) 阅读启动、迁移与服务组装；退出协调见 [App.Shutdown.cs](TractorTool/App.Shutdown.cs)，Windows 会话消息适配见 [WindowsSessionShutdown](TractorTool/Platform/WindowsSessionShutdown.cs)。再看 [MainViewModel](TractorTool/ViewModels/MainViewModel.cs) 和 [MainWindow](TractorTool/Views/MainWindow.axaml) 如何组织导航与页面。按关注的功能继续定位：

| 关注点 | 主要入口 |
| --- | --- |
| 插件发现与装载 | [目录扫描](TractorTool.Core/Plugins/PluginDiscovery.cs)、[SDK 兼容](TractorTool.Core/Plugins/PluginManifest.cs)、[加载准备](TractorTool.Core/Plugins/PluginPreparation.cs)、[程序集隔离](TractorTool.Core/Plugins/PluginLoadContext.cs) |
| 初始化与界面发布 | [插件生命周期](TractorTool.Core/Plugins/PluginHost.cs)、[启动协调](TractorTool/Services/PluginStartup.cs)、[页面导航](TractorTool/ViewModels/MainViewModel.cs)、[托盘注册](TractorTool/Services/TrayService.cs) |
| 宿主页头与主页 | [页头与导航图标](TractorTool/Views/MainWindow.axaml)、[工具卡片与自适应布局](TractorTool/Views/HomeView.axaml)、[插件列表刷新与搜索](TractorTool/ViewModels/PluginsViewModel.cs)、[主页摘要与打开操作](TractorTool/ViewModels/HomeViewModel.cs) |
| 插件版本与依赖 | [活动与历史引用](TractorTool.Core/Plugins/PluginPackageReferences.cs)、[下载声明解析](TractorTool.Core/Packages/PackageSources.cs)、[安装确认与清理](TractorTool.Core/Packages/PackageManagement.cs) |
| 安装、更新与回退 | [管理状态](TractorTool.Core/Plugins/PluginManager.cs)、[程序目录](TractorTool.Core/Plugins/PluginInstallation.cs)、[数据快照](TractorTool.Core/Plugins/PluginRecoverySnapshots.cs)、[历史清理请求](TractorTool.Core/Plugins/PluginHistoryCleanup.cs) |
| 依赖来源与安装 | [申请与租约](TractorTool.Core/Packages/ExternalPackageService.cs)、[引用与确认](TractorTool.Core/Packages/PackageManagement.cs)、[来源配置](TractorTool.Core/Packages/DependencySourceCatalog.cs)、[声明解析](TractorTool.Core/Packages/PackageSources.cs)、[制品准备](TractorTool.Core/Packages/PackageInstaller.cs)、[安装与恢复](TractorTool.Core/Packages/PackageStorage.cs)、[收据校验](TractorTool.Core/Packages/PackageReceipt.cs) |
| Python 与 Node 环境 | [跨版本复用、引用与租约](TractorTool.Core/Packages/Environments/ManagedEnvironmentService.cs)、[缓存维护](TractorTool.Core/Packages/Environments/ManagedEnvironmentCache.cs)、[共享安装流程](TractorTool.Core/Packages/Environments/EnvironmentInstaller.cs)、[环境存储](TractorTool.Core/Packages/Environments/EnvironmentStorage.cs)、[单个环境迁移](TractorTool.Core/Packages/Environments/ManagedEnvironmentMigration.cs)、[Python](TractorTool.Core/Packages/Python/)、[Node](TractorTool.Core/Packages/Node/) |
| 工具进程 | [ProcessRunner](TractorTool.Core/Processes/ProcessRunner.cs)、[WindowsProcessSession](TractorTool/Platform/WindowsProcessSession.cs) |
| 日志与任务 | [AppLog](TractorTool.Core/Logging/AppLog.cs)、[BackgroundTaskService](TractorTool.Core/Tasks/BackgroundTaskService.cs)；界面入口见 [运行记录](TractorTool/ViewModels/LogsViewModel.cs)、[任务进度](TractorTool/ViewModels/TasksViewModel.cs) |
| 配置与数据位置 | [AppPaths](TractorTool.Core/Storage/AppPaths.cs)、[JsonFileStore](TractorTool.Core/Storage/JsonFileStore.cs) |
| 数据迁移 | [启动事务](TractorTool.Core/Storage/DataRootMigration.cs)、[目标归属](TractorTool.Core/Storage/MigrationTarget.cs)、[文件复制与校验](TractorTool.Core/Storage/MigrationFiles.cs)、[环境重建](TractorTool.Core/Storage/LanguageEnvironmentDataMigration.cs)、[旧根清理](TractorTool.Core/Storage/MigrationSourceCleanup.cs) |
| 共享 UI 与宿主外观 | [公共控件](TractorTool.UI/Controls)、[共享样式](TractorTool.UI/Styles/SharedStyles.axaml)；宿主导航样式见 [ShellStyles](TractorTool/Styles/ShellStyles.axaml) |

详细公共设计见 [软件架构](Docs/ARCHITECTURE.md)，新增工具的接入与内部组织见 [插件开发规范](Docs/PLUGIN_DEVELOPMENT.md)。上图是源码布局，安装后的插件与用户数据位置见前文[数据放在哪里](#数据放在哪里)；`bin/`、`obj/`、`artifacts/` 为生成产物，不是新的框架层。

## 项目文档

- [文档导航](Docs/README.md)：按需要查阅，避免重复阅读全部上下文。
- [产品需求](Docs/TractorTool.md)与[软件架构](Docs/ARCHITECTURE.md)：产品范围和模块边界。
- [插件开发规范](Docs/PLUGIN_DEVELOPMENT.md)：协议、清单、共享样式和独立打包。
- [开发与验收](Docs/DEVELOPMENT.md)：当前状态、验证证据与未关闭事项。
- [开发上下文](Docs/PROJECT_CONTEXT.md)：接续开发的简短快照。

反馈问题时，请附软件/插件版本、Windows 版本、复现步骤和相关日志；分享前移除日志或截图中的个人路径及敏感内容。功能建议请说明使用场景；新增工具优先考虑独立插件。

## 许可与致谢

除另有标注外，TractorTool 的自有源码采用 [Mozilla Public License 2.0（MPL-2.0）](LICENSE)，包括宿主、Core、Contracts、UI、官方插件、构建脚本和测试。许可声明和源码获取方式见 [TractorTool-SOURCE.txt](TractorTool-SOURCE.txt)。

允许商用和修改。对外分发二进制时，须按 MPL-2.0 向接收者提供受其覆盖的对应源码（含修改）并说明获取方式。仅通过公开 SDK 独立开发、未包含本项目受许可代码的插件，可由作者自行选择许可。详见 [Mozilla 官方 FAQ](https://www.mozilla.org/en-US/MPL/2.0/FAQ/)。

第三方组件、字体、图标及外部工具保留各自许可，详见 [第三方声明](THIRD-PARTY-NOTICES.md) 和插件随附材料。代码许可不授予使用 TractorTool 名称或标识进行官方背书的权利。

# TractorTool 开发上下文

更新日期：2026-12-30。本页只保留接续工作所需信息。实现、验收和未关闭项统一看 [DEVELOPMENT](DEVELOPMENT.md#current-status)，命令与逐轮证据归 [PROJECT_HISTORY](PROJECT_HISTORY.md)。

## 1. 当前工作

**语言环境复用**　[E199](PROJECT_HISTORY.md#evidence-environment-reuse) 允许同一插件升级或回退后沿用安装条件相同的 Python 和 Node 环境。Packages 详情显示创建版本，引用列表显示使用该环境的各版本。已有副本不自动删除。验收见[开发台账](DEVELOPMENT.md#current-status)。

**[AI 字幕](Plugins/AiSubtitle.md)**　0.5.1 独立包对 Cohere 识别截断的片段局部重试。按[试用步骤](Plugins/AiSubtitle.md#下载模型与试用)更新，可沿用 0.5.0 的模型和环境。请用原片重新生成，核对之前中断处及片尾。若出现「定位待补原文」，检查补写、补译和导出确认。实机待验项见 [A35](DEVELOPMENT.md#a35)。

**项目许可**　[E194](PROJECT_HISTORY.md#evidence-mpl-distribution) 基于 `Dev / cf442fb`。宿主和官方插件统一附 [MPL-2.0](../LICENSE) 全文与[源码获取说明](../TractorTool-SOURCE.txt)，仓外插件保留作者的授权。隔离结果与待验项见[开发台账](DEVELOPMENT.md#current-status)。

**发布维护**　`cf442fb` 已合入 [E191](PROJECT_HISTORY.md#evidence-local-publish-entry) 的单插件选择、[E192](PROJECT_HISTORY.md#evidence-plugin-archive-policy) 的 ZIP 校验和宿主文件增删检查，以及 [E193](PROJECT_HISTORY.md#evidence-distribution-entry) 的本地与 CI 统一分发入口。仓外构建仍可指定工程和 SDK。

**清单读取**　[E190](PROJECT_HISTORY.md#evidence-manifest-readers) 接续 E189（`Dev / 1283c88`）。变更清单规则时同时核对 [ManifestValidator](../TractorTool.Core/Plugins/PluginManifest.cs) 与 [打包预检](../scripts/Read-PluginManifest.ps1)。两边共用独立插件样本，历史清理仍只检查版本归属。

**启动与迁移**　[E189](PROJECT_HISTORY.md#evidence-startup-migration-scans) 仅合并初始化结束后的结果写入。移动程序和用户数据前的阶段记录、切换数据根前的全量复验及清理前复查仍须分别执行。

**宿主**　[E188](PROJECT_HISTORY.md#evidence-snapshot-consent) 核对升级回退后的嵌套文件与空目录、取消申请后立即重试的安装确认，以及插件重试成功后设置页的错误提示是否消失。[E187](PROJECT_HISTORY.md#evidence-environment-inventory) 的 Python / Node 环境复验优化已有用户正向反馈。

**PS图层导入AE**　0.1.10 批量复用副本已提交至 `Dev / 7f03e12`。[0.1.13 开发包](DEVELOPMENT.md#development-artifacts) 支持 [14 类原生调整层](Plugins/PsToAe.md#原生调整层)和 [图层混合模式](Plugins/PsToAe.md#图层混合模式)。除“正常”外的 26 种混合模式已在 AE 中回读，低填充颜色加深有色差。穿透组外层显示正常，需进入预合成核对内部模式。真实组仅核对了只读计划。A34 重点复核真实工程的调色与蒙版、渐变共存、撤销和重开，另测大型 PSB 性能与取消清理。AE 根级与 AEP 同级复用 `TractorTool`，不要移动旧版素材。

**待用户验收**　[E170 宿主页头与主页](PROJECT_HISTORY.md#evidence-home-layout) 已统一四个宿主页面的页头与侧栏图标。主页卡片随插件管理操作更新，独立于管理页搜索。宿主与检查工程已编译，E169 的回归结果不覆盖本次调整。

**E169 回归基线为 `Dev / bf65ce0`。** 基于 `main / 31cb8a2`，包含 [E166 外部依赖服务](PROJECT_HISTORY.md#evidence-package-service-roles)、[E167 插件管理、迁移与语言环境](PROJECT_HISTORY.md#evidence-host-service-roles) 和 [E168 加载、依赖与任务](PROJECT_HISTORY.md#evidence-startup-dependency-tasks)。插件 SDK、业务插件、数据布局和持久化格式保持不变。

[E169 本地隔离回归](PROJECT_HISTORY.md#evidence-host-refactor-regression) 已通过，Core 459/459，发布宿主离屏集成 120/120，分发规则通过，235 个宿主文件哈希不变。用户反馈本机测试未发现问题。本轮未核验远端 CI，真实场景的覆盖范围见[开发台账](DEVELOPMENT.md#current-status)。

宿主版本为 **2.0.2**，标签为 `v2.0.2`。随包的 PS图层导入AE 更新至 0.1.13。Contracts API 1.11 / UI API 1.6、Avalonia 12.1.6 和其他插件版本保持不变。发布准备见 [E186](PROJECT_HISTORY.md#evidence-release-202)，兼容边界见[插件规范](PLUGIN_DEVELOPMENT.md)。

插件异步等待期间可先打开已就绪工具，管理操作等完整加载后开放。工具和 DLL 只按当前声明下载，历史与待激活版本保留清理保护。任务摘要保存后才对列表可见。

重试与清理要保留三个边界。程序或数据移出前先保存阶段。数据根切换后只按持久化清单清理旧根。新环境记录开始提交后，保留尚不能确定归属的文件供恢复。其余专项见[验收台账](DEVELOPMENT.md#acceptance)。

## 2. 接续时必须保留

- **测试归用户**：已有常规使用反馈与隔离回归仅覆盖记录中的版本和范围；真实 UI、硬件及未关闭项见[验收台账](DEVELOPMENT.md#acceptance)。闪动保持官方后端，不恢复已撤回的实验；E94 两项 P2 继续暂缓。
- **工作区与范围**：接续时核对工作区和远端状态，保留其他开发者改动。发布门禁及标签结果见开发台账中的 A22。
- **已确认的框架边界**：外部依赖只有 Packages/依赖来源，默认 GitHub/PyPI/npm，不恢复自有源；发布自动识别 Plugins 一级目录的清单与唯一工程，不恢复额外名单。细节见[架构](ARCHITECTURE.md#packages)及[脚本规则](../scripts/README.md#随包插件自动识别)。
- **语言环境**：Windows x64、固定工具链与锁输入，禁用安装脚本；迁移在最终目标重建。pnpm 缓存只兼容已核验的登记链接，不放宽载荷或未知链接保护；规则见[Python](PLUGIN_DEVELOPMENT.md#python-environments) / [Node](PLUGIN_DEVELOPMENT.md#node-environments)。
- **工作约定**：子代理选择、框架变更及发布授权遵循根 [AGENTS.md](../AGENTS.md) 和用户当前指示。

## 3. 代码入口

| 工作 | 入口 |
| --- | --- |
| 显式退出与系统会话 | [App.Shutdown](../TractorTool/App.Shutdown.cs)、[WindowsSessionShutdown](../TractorTool/Platform/WindowsSessionShutdown.cs)、[消息回归](../tests/TractorTool.IntegrationChecks/WindowsSessionShutdownChecks.cs) |
| 启动与数据目录 | [启动组装](../TractorTool/App.axaml.cs)、[AppPaths](../TractorTool.Core/Storage/AppPaths.cs)、[DataDirectories](../TractorTool.Core/Storage/DataDirectories.cs) |
| 迁移与收尾 | [启动事务](../TractorTool.Core/Storage/DataRootMigration.cs)、[目标标记](../TractorTool.Core/Storage/MigrationTarget.cs)、[复制与摘要](../TractorTool.Core/Storage/MigrationFiles.cs)、[旧根清理](../TractorTool.Core/Storage/MigrationSourceCleanup.cs) |
| 进程清理与回归 | [WindowsProcessSession](../TractorTool/Platform/WindowsProcessSession.cs)、[ProcessRunner](../TractorTool.Core/Processes/ProcessRunner.cs)、[ProcessChecks](../tests/TractorTool.Checks/ProcessChecks.cs) |
| 独立打包 | [Build-Plugin](../scripts/Build-Plugin.ps1)、[Verify-PluginHost](../scripts/Verify-PluginHost.ps1)、[脚本边界](../scripts/README.md) |
| AB 审片 | [源码入口](../Plugins/TractorTool.Plugins.MediaCompare/README.md)、[需求与验收](Plugins/MediaCompare.md)、[当前状态](DEVELOPMENT.md#media-compare) |
| PS图层导入AE | [源码入口](../Plugins/TractorTool.Plugins.PsToAe/README.md)、[用法与验收](Plugins/PsToAe.md)、[当前状态](DEVELOPMENT.md#ps-to-ae) |
| 发现、加载与发布 | [目录扫描](../TractorTool.Core/Plugins/PluginDiscovery.cs)、[文件准备](../TractorTool.Core/Plugins/PluginPreparation.cs)、[生命周期](../TractorTool.Core/Plugins/PluginHost.cs)、[启动协调](../TractorTool/Services/PluginStartup.cs)、[界面发布](../TractorTool/ViewModels/MainViewModel.cs) |
| 兼容与引用 | [SDK 版本](../TractorTool.Core/Plugins/PluginManifest.cs)、[插件依赖引用](../TractorTool.Core/Plugins/PluginPackageReferences.cs)、[重启与复用检查](../tests/TractorTool.Checks/PackageChecks.References.cs) |
| 日志与任务 | [写入与快照](../TractorTool.Core/Logging/AppLog.cs)、[任务状态](../TractorTool.Core/Tasks/BackgroundTaskService.cs)、[进度列表](../TractorTool/ViewModels/TasksViewModel.cs) |
| 插件管理与回退 | [状态提交](../TractorTool.Core/Plugins/PluginManager.cs)、[程序目录](../TractorTool.Core/Plugins/PluginInstallation.cs)、[用户数据快照](../TractorTool.Core/Plugins/PluginRecoverySnapshots.cs)、[历史清理](../TractorTool.Core/Plugins/PluginHistoryCleanup.cs) |
| 工具与原生归档 | [来源配置](../TractorTool.Core/Packages/DependencySourceCatalog.cs)、[声明与解析](../TractorTool.Core/Packages/PackageSources.cs)、[安装准备](../TractorTool.Core/Packages/PackageInstaller.cs)、[目录与恢复](../TractorTool.Core/Packages/PackageStorage.cs)、[安装收据](../TractorTool.Core/Packages/PackageReceipt.cs) |
| 外部依赖扩展 | [公开包契约](../TractorTool.Contracts/Packages/IExternalPackageService.cs)、[包定义](../TractorTool.Core/Packages/PackageDefinitions.cs)、[包服务](../TractorTool.Core/Packages/ExternalPackageService.cs)、[清单投影](../scripts/Read-PluginManifest.ps1)；新增设计与目录见[架构 7.3](ARCHITECTURE.md#dependency-extension) |
| Python 环境 | [声明与工具链](../TractorTool.Core/Packages/Python/PythonEnvironmentDefinitions.cs)、[安装](../TractorTool.Core/Packages/Python/PythonEnvironmentInstaller.cs)、[服务与占用](../TractorTool.Core/Packages/Python/PythonEnvironmentService.cs)、[迁移重建](../TractorTool.Core/Packages/Python/PythonEnvironmentMigration.cs)、[真实夹具](../tests/PythonEnvironmentProbePlugin/README.md) |
| Node 环境 | [Node 安装](../TractorTool.Core/Packages/Node/NodeEnvironmentInstaller.cs)、[输入策略](../TractorTool.Core/Packages/Node/NodeInputPolicy.cs)、[真实 npm 夹具](../tests/NodeEnvironmentProbePlugin/README.md) |
| 共享环境事务 | [请求与租约](../TractorTool.Core/Packages/Environments/ManagedEnvironmentService.cs)、[安装发布](../TractorTool.Core/Packages/Environments/EnvironmentInstaller.cs)、[环境记录](../TractorTool.Core/Packages/Environments/EnvironmentStorage.cs)、[单个环境重建](../TractorTool.Core/Packages/Environments/ManagedEnvironmentMigration.cs)、[混合迁移](../TractorTool.Core/Storage/LanguageEnvironmentDataMigration.cs) |
| 分发与维护 | [Build-Distribution](../scripts/Build-Distribution.ps1)、[自动检查入口](DEVELOPMENT.md#automated-checks) |

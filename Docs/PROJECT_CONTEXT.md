# TractorTool 开发上下文

更新日期：2026-12-12。本页只保留接续工作所需信息。实现、验收和未关闭项统一看 [DEVELOPMENT](DEVELOPMENT.md#current-status)，命令与逐轮证据归 [PROJECT_HISTORY](PROJECT_HISTORY.md)。

## 1. 当前工作

**当前为 E165 CI 检查夹具修正，基于已推送的 `main / 909c62c`，尚未提交。** E164 宿主三项修复已提交；本轮只处理 Windows junction 夹具的原生长路径和离屏启动退出检查的窗口复用。宿主生产代码、公开契约、插件声明及持久格式均不变。

**验证与授权**：用户允许本轮隔离自动回归，同一发布验证脚本已通过，GPT‑6.2‑SOL/high 子代理静态复核无阻断；结果统一见[开发台账](DEVELOPMENT.md#current-status)，失败与复验过程见 [E165](PROJECT_HISTORY.md#evidence-ci-fixture-path-window)。未运行真实主窗口或修改应用数据。提交与推送待后续授权，远端修复结果尚未验证。

产品版本仍为 **2.0.0**，已发布标签和附件不变；当前 Contracts API 1.11 / UI API 1.6、Avalonia 12.1.6。正式发布结果见 [E163](PROJECT_HISTORY.md#evidence-release-200-check-fix)，不覆盖 E164 修复；兼容边界见[插件规范](PLUGIN_DEVELOPMENT.md)。

**接续重点**：先按授权提交修正并核对远端门禁；E164 真实系统退出等专项见[下一步](DEVELOPMENT.md#next)。系统回调限时等待不能抢占同步卡死；坏记录保留，恢复后重启再读，迁移仍严格拒绝。历史清理及其他专项待验项保留在[验收台账](DEVELOPMENT.md#acceptance)，跨插件版本共享环境不在本轮范围。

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
| 数据迁移与默认初始化 | [AppPaths](../TractorTool.Core/Storage/AppPaths.cs)、[DataDirectories](../TractorTool.Core/Storage/DataDirectories.cs)、[DataRootMigration](../TractorTool.Core/Storage/DataRootMigration.cs)、[PluginManager](../TractorTool.Core/Plugins/PluginManager.cs)、[启动组装](../TractorTool/App.axaml.cs) |
| 进程清理与回归 | [WindowsProcessSession](../TractorTool/Platform/WindowsProcessSession.cs)、[ProcessRunner](../TractorTool.Core/Processes/ProcessRunner.cs)、[ProcessChecks](../tests/TractorTool.Checks/ProcessChecks.cs) |
| 独立打包 | [Build-Plugin](../scripts/Build-Plugin.ps1)、[Verify-PluginHost](../scripts/Verify-PluginHost.ps1)、[脚本边界](../scripts/README.md) |
| AB 审片 | [源码入口](../Plugins/TractorTool.Plugins.MediaCompare/README.md)、[需求与验收](Plugins/MediaCompare.md)、[当前状态](DEVELOPMENT.md#media-compare) |
| 发现、装载与结果记录 | [PluginHost](../TractorTool.Core/Plugins/PluginHost.cs)、[PluginLoadContext](../TractorTool.Core/Plugins/PluginLoadContext.cs)、[MainViewModel](../TractorTool/ViewModels/MainViewModel.cs)、[接入规范](PLUGIN_DEVELOPMENT.md) |
| 归档依赖 | [PackageDownload](../TractorTool.Core/Packages/PackageDownload.cs)、[PackageArchive](../TractorTool.Core/Packages/PackageArchive.cs)、[PackageSources](../TractorTool.Core/Packages/PackageSources.cs)、[组合安装](../TractorTool.Core/Packages/PackageInstallation.cs) |
| 外部依赖扩展 | [公开包契约](../TractorTool.Contracts/Packages/IExternalPackageService.cs)、[包定义](../TractorTool.Core/Packages/PackageDefinitions.cs)、[包服务](../TractorTool.Core/Packages/ExternalPackageService.cs)、[清单投影](../scripts/Read-PluginManifest.ps1)；新增设计与目录见[架构 7.3](ARCHITECTURE.md#dependency-extension) |
| Python 环境 | [声明与工具链](../TractorTool.Core/Packages/Python/PythonEnvironmentDefinitions.cs)、[安装](../TractorTool.Core/Packages/Python/PythonEnvironmentInstaller.cs)、[服务与占用](../TractorTool.Core/Packages/Python/PythonEnvironmentService.cs)、[迁移重建](../TractorTool.Core/Packages/Python/PythonEnvironmentMigration.cs)、[真实夹具](../tests/PythonEnvironmentProbePlugin/README.md) |
| Node 与共享环境 | [Node 安装](../TractorTool.Core/Packages/Node/NodeEnvironmentInstaller.cs)、[输入策略](../TractorTool.Core/Packages/Node/NodeInputPolicy.cs)、[共享事务](../TractorTool.Core/Packages/Environments/ManagedEnvironmentService.cs)、[混合迁移](../TractorTool.Core/Storage/LanguageEnvironmentDataMigration.cs)、[真实 npm 夹具](../tests/NodeEnvironmentProbePlugin/README.md) |
| 分发与维护 | [Build-Distribution](../scripts/Build-Distribution.ps1)、[自动检查入口](DEVELOPMENT.md#automated-checks) |

# TractorTool 文档导航

本文只说明文档职责和阅读入口，不记录开发进度或验收结果。

## 文档归属

| 文档 | 负责什么 | 不放什么 |
| --- | --- | --- |
| [项目首页](../README.md) | 面向 GitHub 访客的框架定位、公共能力、源码职责图、使用与开发入口 | 具体插件的功能/参数/内部目录、逐项验收台账、实施流水账、未发布的下载链接 |
| [脚本说明](../scripts/README.md) | 各构建/维护脚本的用途、调用关系、常用参数和产物位置 | 第二套发布实现、验收台账或重复命令教程 |
| [产品需求](TractorTool.md) | 软件目标、宿主行为、首版范围与需求编号 R01–R17 | 插件内部模型、命令实现、开发流水账 |
| [软件架构](ARCHITECTURE.md) | 模块依赖、公共资源所有权、装载/事务/失败边界及源码入口 | 具体插件业务、重复 SDK 字段/版本表、控件尺寸、操作教程和历史过程 |
| [插件开发规范](PLUGIN_DEVELOPMENT.md) | 所有插件共同遵守的 SDK、源码组织、清单、依赖、页面、生命周期、打包与验证规则 | 单个插件的业务需求及项目进度 |
| 插件源码目录内的 README（如 [SystemHud](../Plugins/TractorTool.Plugins.SystemHud/README.md)） | 实际职责目录、阅读顺序、修改落点，以及设计/构建入口链接 | 第二套 SDK 规则、业务设计或当前验收台账 |
| [剪贴板历史插件](Plugins/ClipboardHistory.md) | 该插件的需求、Windows API 边界、交互、设计与验收方法 | 宿主通用机制和其他插件业务 |
| [视频多版本导出插件](Plugins/VideoExport.md) | 该插件的需求、预设/队列/媒体处理设计与验收方法 | 宿主包下载器和通用任务服务的实现 |
| [系统数据HUD 插件](Plugins/SystemHud.md) | 首版范围、插件内部职责、采集/凭据、页面与窗口行为及验收方法 | 宿主悬浮窗平台、重复进度台账 |
| [文件夹版本历史插件](Plugins/FolderHistory.md) | 本地无密码、目录内历史、固定引擎接入与恢复边界、实施顺序和验收方法 | 当前验收台账、宿主备份平台、重复进度记录 |
| [AB 审片插件](Plugins/MediaCompare.md) | 双素材播放、联动视图、原生媒体与 GPU 边界及验收方法 | 宿主媒体框架、当前验收台账或性能承诺 |
| [PS图层导入AE](Plugins/PsToAe.md) | Adobe 连接、分层、预合成与图层混合模式、原生调整层与蒙版、剪贴与可编辑样式、临时文件和验收方法 | 宿主自动化框架、当前验收台账 |
| [AI 字幕](Plugins/AiSubtitle.md) | [升级与试用](Plugins/AiSubtitle.md#下载模型与试用)、[内部架构](Plugins/AiSubtitle.md#subtitle-architecture)、Cohere 多语种识别与截断恢复、Index 翻译、模型续传、草稿校对、SRT 导出与 Vulkan 验收 | 宿主通用模型管理、当前验收台账 |
| [开发与验收](DEVELOPMENT.md) | **唯一的当前状态台账**：代码摘要、阶段出口、逐项验收、当前操作和待办 | 完整历史过程、旧命令、重复接入教程 |
| [开发上下文](PROJECT_CONTEXT.md) | 当前交接、用户决定、关键入口和下一步的精简摘要 | 第二套验收台账、完整变更历史 |
| [项目历史](PROJECT_HISTORY.md) | 已完成轮次的 E 编号记录、真实命令、失败、证据、M1 回归清单及参考调研；按需查阅 | 当前待办的唯一副本、重新定义现行产品语义 |
| [根 AGENTS.md](../AGENTS.md) | Agent 工作约定、阅读顺序、修改与验证边界 | 每轮开发过程和第二份架构说明 |

项目许可见 [MPL-2.0](../LICENSE)，适用范围和源码获取方式见 [TractorTool-SOURCE.txt](../TractorTool-SOURCE.txt)。图标母版及导出方法见 [Artwork](../Artwork/README.md)，第三方许可见 [THIRD-PARTY-NOTICES.md](../THIRD-PARTY-NOTICES.md)。随 ZIP 提供的用户说明见 [packaging/README.txt](../packaging/README.txt)，分发操作和验收仍集中在开发台账。参考截图暂保留在 Docs 根目录，不为整理目录移动现有资产。

## 怎么阅读

- 首次了解项目可从根 README 的[源码目录与文件职责](../README.md#设计与结构)入手，按[阅读与修改入口](../README.md#阅读与修改入口)定位实现。服务边界见[架构](ARCHITECTURE.md)，验证状态见[开发与验收](DEVELOPMENT.md#current-status)。
- 接续开发：按根 AGENTS.md 阅读产品需求、架构、开发与验收、开发上下文，再核对源码。
- **默认不读项目历史**。只有追查某次变更、选型依据、命令或回归时，才通过 E 编号/主题索引读取相关片段；归档 M1 不表示将历史缺证项改为通过。
- 开发或修改插件：加读[源码组织规范](PLUGIN_DEVELOPMENT.md#source-organization)及其余接入规则、`Docs/Plugins/<插件名>.md`；已有源码 README 时沿其阅读入口定位文件。首版两个插件使用相同公开 SDK；独立测试插件只是机制夹具。
- 了解“做到了什么、是否通过”：只以开发与验收中的当前状态及对应证据为准。插件文档中的设计、示例和验收方法不代表已有实现。

## 引用与依赖的查阅顺序

- **需求 → 设计 → 接入**：产品说明定义行为，架构定义框架如何实现，插件规范定义调用方必须遵守的协议；互相链接，不复制整段规则。具体插件只描述自身业务并引用公共规范。
- **源码与版本**：工程引用见各 `.csproj`；框架 NuGet 版本集中在 `Directory.Packages.props`，业务私有库由对应插件工程定版。SDK 工具链见 `global.json`，产品版本见 `Directory.Build.props`，接口版本见公开 API 定义，插件身份与外部工具资料见 `plugin.json`。解决方案分组不建立程序集依赖。
- **依赖分类**：[架构分层](ARCHITECTURE.md#1-当前代码与目标结构)解释工程依赖方向；[插件依赖表](PLUGIN_DEVELOPMENT.md#dependency-kinds)区分 .NET 运行时、共享 SDK、私有库、外部工具、原生运行库及 Python/Node 环境；[脚本说明](../scripts/README.md)解释构建工具及许可收集边界。
- **外部依赖扩展**：[产品要求](TractorTool.md#dependency-extension-requirements) → [架构与分类目录](ARCHITECTURE.md#dependency-extension) → [DLL](PLUGIN_DEVELOPMENT.md#native-library-packages) / [Python](PLUGIN_DEVELOPMENT.md#python-environments) / [Node](PLUGIN_DEVELOPMENT.md#node-environments) 接入 → [实施与验收](DEVELOPMENT.md#dependency-extension-plan)。代码、发布与运行验收分别确认，不把规划当成可调用接口。
- **依赖来源**：[使用说明](../README.md#依赖来源怎么用)解释新增来源、离线复用与镜像边界；[包管理设计](ARCHITECTURE.md#packages)说明来源匹配与事务；具体声明见[GitHub](PLUGIN_DEVELOPMENT.md#package-source-maintenance)、[上游归档](PLUGIN_DEVELOPMENT.md#native-archive-packages)及对应语言环境规范。
- **故障恢复**：插件变更看[安装与恢复](ARCHITECTURE.md#24-安装更新禁用和卸载)，数据迁移或重置看[存储设计](ARCHITECTURE.md#storage)；当前操作与检查入口查[开发与验收](DEVELOPMENT.md#workflow)，具体故障证据从台账追溯历史。
- **状态 → 证据**：开发台账链接具体历史记录，交接只摘录当前约束和下一步；历史可以说明旧方案，不能成为当前规则的唯一入口。参考项目、截图与调研放历史，不扩充日常必读链。

## 怎么维护

1. 宿主需求变更写产品需求；公共结构和服务边界变更写架构；跨插件接入规则变更写插件规范；具体业务变更只写对应插件文档。
2. 保留需求 R、验收 A 和证据 E 编号。当前验收状态只写 DEVELOPMENT.md，历史执行详情只写 PROJECT_HISTORY.md；产品中的插件条目仍是范围索引。
3. 实质性进展替换 DEVELOPMENT.md 的当前摘要、更新验收状态，再刷新 PROJECT_CONTEXT.md。交接只保留当前边界、关键入口和下一步，不复制整个架构或验收表；插件详细验收方法链接到对应文档。已完成的轮次归历史并链接，同轮后续 Review 归回对应 E 编号；未关闭问题、仍有效约束及当前操作入口不得只留在归档。当前可用产物入口只维护在[开发台账](DEVELOPMENT.md#local-artifacts)，注明观察范围；旧产物路径、校验记录及停用状态归对应历史记录，当前文档仅留索引。文件存在不代替校验或运行证据。
4. 新增正式插件时，在 Docs/Plugins 下建立一份文档，包含范围、需求、宿主依赖、内部设计、错误边界与验收方法，并从本页链接。不另建插件专属的 Agent 指令入口。
5. 用户新指示优先于旧文档；整理结构不能删减已确认语义，不能将待验证方案改写成已实现。
6. 跨文档链接优先使用稳定锚点；改标题时检查反向引用。源码路径与本地锚点做静态核对，外部链接、构建和运行是否验证分别报告，不以链接存在推定内容仍然有效。

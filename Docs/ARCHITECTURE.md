# TractorTool 软件架构

更新日期：2026-12-29。本文维护框架的模块职责、资源所有权、事务与失败边界；具体业务归插件，参数限制及 SDK 接入规则见[插件开发规范](PLUGIN_DEVELOPMENT.md)。目录导航见[项目首页](../README.md#设计与结构)，需求见[产品说明](TractorTool.md)，实现与验收状态只以[开发台账](DEVELOPMENT.md#current-status)为准。

## 1. 当前代码与目标结构

框架基于 .NET 10、Avalonia、MVVM，Windows 优先。项目清单见 [TractorTool.slnx](../TractorTool.slnx)，.NET SDK 版本见 [global.json](../global.json)。[Directory.Packages.props](../Directory.Packages.props) 统一维护框架使用的 NuGet 版本，宿主公开的 Avalonia 兼容常量取自该基线。仅供插件业务使用的库由插件在自己的工程中定版并随包交付。

| 模块 | 职责 | 项目依赖边界 |
| --- | --- | --- |
| `TractorTool` | 应用入口、服务组装、窗口/导航/托盘、公共管理页面、Windows 适配 | 直接引用 Core、UI，经两者传递引用 Contracts；不引用具体插件 |
| `TractorTool.Contracts` | 插件生命周期、任务、进程、依赖、路径、配置和日志契约 | 无 Avalonia、Win32 或业务模型 |
| `TractorTool.Core` | 插件装载/管理、公共任务、包事务、进程协调、存储与日志策略 | 仅 Contracts；平台实现由宿主注入 |
| `TractorTool.UI` | 页面/托盘注册契约、通用控件、主题和动效 | Contracts、Avalonia、FluentAvalonia；不引用宿主/Core |
| `Plugins/` | 独立业务、页面、设置及专属平台适配 | 仅公开 Contracts/UI 与私有依赖 |
| `tests/` | 对应模块的检查与独立插件夹具 | 被测模块；验证层级见开发台账 |

宿主通过公开契约连接插件，只管理公共资源和交互；业务参数、执行策略及结果校验由插件承担。新增公共接口必须有真实消费方，不预建空服务或通用业务平台。

```mermaid
flowchart TD
    App[TractorTool 宿主] --> Core
    App --> UI
    Core --> Contracts
    UI --> Contracts
    Plugin[独立插件] --> UI
    Plugin --> Contracts
    Plugin -. 通过契约调用 .-> Core
```

实线是项目依赖，虚线是运行时调用；实际引用见[宿主](../TractorTool/TractorTool.csproj)、[Core](../TractorTool.Core/TractorTool.Core.csproj)、[UI](../TractorTool.UI/TractorTool.UI.csproj)及[Contracts](../TractorTool.Contracts/TractorTool.Contracts.csproj)工程。插件纳入解决方案不等于宿主静态引用它。源码/发布 SDK 两种构建模式见[插件构建规范](PLUGIN_DEVELOPMENT.md#6-开发构建与安装验证)，运行时依赖分类见[依赖表](PLUGIN_DEVELOPMENT.md#dependency-kinds)。运行时只加载 `<AppRoot>/Plugins/<PluginId>/<Version>`，与仓库的插件工程目录无关。

## 2. 插件协议与装载

### 2.1 分发单元

插件 ZIP 包含根清单 `plugin.json`、入口 DLL、私有依赖、资源和许可。清单先于代码校验；禁用、不兼容或损坏的插件只显示元数据，不执行入口。字段与版本兼容规则只维护在[清单规范](PLUGIN_DEVELOPMENT.md#2-插件清单与兼容性)。

目录发现、ZIP 安装和历史清理共用 [ManifestValidator](../TractorTool.Core/Plugins/PluginManifest.cs) 读取清单，在解码前限制字节数。发现和安装继续校验声明，安装还要核对包内文件与宿主兼容性。历史清理只核对清单 ID、版本与目录归属，旧版本无需满足当前 SDK 或依赖要求。

管理状态明确选定活动版本；未管理的同 ID 多版本报冲突，不猜测最高版本。有效的外部依赖声明不要求预先安装，缺包或来源不可用在实际申请时处理，不阻止页面加载。清单值不作为 shell 命令执行。

### 2.2 公开扩展点

| 契约 | 所有权与用途 |
| --- | --- |
| `IPlugin`、`PluginContext`、`IPluginBackgroundService` | 宿主持有插件实例与生命周期；上下文提供按插件限定的服务作用域 |
| `IPluginUiModule`、`IPluginTrayModule` | UI SDK 提供页面/设置工厂及可选托盘菜单注册；宿主不解释业务字段 |
| `IBackgroundTaskService`、`IBackgroundTask` | 登记有限任务或整批、执行句柄、进度与取消 |
| `IExternalPackageService`、`IProcessRunner` | 依赖申请/租约与受管理进程执行 |
| `IAppPaths`、`IPluginSettingsStore`、`IAppLog` | 所属目录、带版本配置与结构化日志 |

Contracts 不包含控件类型；Avalonia 页面契约只在 UI 工程。宿主页由 [MainViewModel](../TractorTool/ViewModels/MainViewModel.cs) 显式创建，插件页由已注册工厂创建，无名称反射兜底，也不要求插件继承宿主 ViewModel。

### 2.3 装载顺序与版本隔离

[App](../TractorTool/App.axaml.cs) 组装服务。[PluginStartup](../TractorTool/Services/PluginStartup.cs) 协调管理状态、依赖引用和界面发布，[PluginHost](../TractorTool.Core/Plugins/PluginHost.cs) 持有插件实例和生命周期。

1. 解析 AppRoot、固定启动配置和 DataRoot，取得启动目录、数据根及插件安装目录锁。有迁移先恢复或完成迁移，再在后台准备设置、日志和业务写入服务。主题、托盘和界面仍由 UI 线程创建。目录锁持有到进程终止，隔离迟到清理。
2. 后台应用待重启变更，[扫描活动版本](../TractorTool.Core/Plugins/PluginDiscovery.cs)，校验路径、标识、平台和 SDK。发现完成前暂停依赖清理，管理记录的中间提交不触发引用重建。扫描结束后发布只读目录列表并首次重建引用，包括空目录。管理状态不可读或安装锁不可得时停止插件装载，宿主保留诊断入口。
3. [加载准备](../TractorTool.Core/Plugins/PluginPreparation.cs) 同时最多处理四个插件的文件检查、程序集装载、语言环境声明快照和数据目录。完成即释放准备名额。插件构造和初始化入口回到宿主 UI 上下文，各插件的异步等待可以重叠。
4. 每个插件初始化完成后串行登记页面、设置和托盘，登记成功后启动常驻活动。注册失败回滚，开始退出后不接受迟到注册。宿主按发现顺序插入已就绪入口，保留当前页面。界面通知失败会报告错误，已提交插件的加载结果仍须保存。
5. 所有初始化结束后，在后台一次保存本批有变化的加载结果，刷新完整目录并开放管理操作。没有变化时不写盘，保存失败保留整批原状态。某个插件一直异步等待时，其他已就绪插件仍可打开，管理操作继续等待。

[PluginLoadContext](../TractorTool.Core/Plugins/PluginLoadContext.cs) 使用 `AssemblyLoadContext` / `AssemblyDependencyResolver`，按以下边界解析：

- **共享 SDK**：宿主构建时把 Contracts、UI 和本次发布提供的 Avalonia 系列、FluentAvalonia、MicroCom.Runtime 记入运行时配置。打包、安装和装载使用这份清单。共享程序集由默认上下文提供并检查版本；宿主、Core 仅供内部使用。插件可通过 UI API 1.6 携带清单外的私有 Avalonia 扩展。
- **私有依赖**：先由插件解析器和入口邻接目录解析；入口、私有托管库和已解析本机库必须位于版本包内，逐级拒绝链接/重解析点。缺失私有依赖或解析后文件消失以 `FileLoadException` 终止，防止全局 `AssemblyResolve` 补救越过隔离。系统本机库由系统解析。
- **.NET 框架**：仅构建 SDK 的 `Microsoft.NETCore.App` 平台清单内名称可回退到运行时；清单[嵌入 Core](../TractorTool.Core/TractorTool.Core.csproj)，缺失则构建失败，部署无需 SDK。不得用名称前缀或包含宿主依赖的整份 TPA 放行；实际版本与平台可用性仍由 .NET 检查。

初始化、页面工厂和任务失败分别记录并隔离普通故障；进程内插件是可信代码，加载上下文不是安全沙箱，不能抢占同步卡死或隔离进程崩溃。

### 2.4 安装、更新、禁用和卸载

[PluginManager](../TractorTool.Core/Plugins/PluginManager.cs) 串行维护 `<PluginRoot>/.management/state.json`，活动选择与待处理请求分开，采用带版本 JSON 原子替换和备份。管理状态归软件安装，不能随外观配置迁移。拖放与文件选择共用同一安装流程；界面区分当前生效状态与重启后目标。

管理器持有安装锁并串行提交状态。程序文件和用户数据走两条独立路径。

| 组件 | 操作与边界 |
| --- | --- |
| [PluginInstallation](../TractorTool.Core/Plugins/PluginInstallation.cs) | 在软件目录解包、核对程序归属及版本摘要、激活、卸载和清理旧版本。安装请求持久化成功后，暂存目录才归该请求持有。冲突或保存前失败只清理本次暂存。 |
| [PluginRecoverySnapshots](../TractorTool.Core/Plugins/PluginRecoverySnapshots.cs) | 在当前数据根保存、校验和恢复插件数据快照。迁移时校验快照与源清单，返回重绑后的恢复记录，由管理器保存。 |

卸载、清理历史版本或回退首次移动程序或数据前，文件操作先通知管理器持久化 `DestructiveStarted`。保存失败则保留原文件和待处理请求。重启后同时核对记录和磁盘现场，避免重复移动或误删。

主记录丢失而备份仍在时停止插件管理，不默认重建或自动回滚启停选择。提交前先暂停依赖清理；提交后的观察者异常不撤销已保存事务，各订阅者独立通知。引用发布失败时同时关闭工具、Python、Node 的清理资格并保留诊断。

同一次引用刷新中，每份待安装或回退清单的语言环境输入只读取并校验一次，得到的快照直接用于引用登记。下一次刷新重新读取。清单缺失或损坏、权限和路径异常均保留诊断并暂停清理，不取消待处理变更。

只有管理启动与目录枚举完成后才保存本轮加载结果；目录写入探针失败不等于枚举或加载失败。已有失败记录保留原始原因，未重新执行的插件不重复改写；完整枚举后确实缺少活动版本仍记录失败。

| 操作 | 提交与恢复规则 |
| --- | --- |
| 安装/更新 | 暂存到 `.management/staging/<Token>`，不执行 DLL；校验路径、链接、体积、清单、共享副本及入口 PE，保存文件摘要。版本目录不可覆盖，更新须提高版本；下次启动复验摘要后移动目录并提交活动选择 |
| 更新备份/回退 | 在旧进程退出、新版本加载前备份完整插件数据到 `<DataRoot>/Data/.plugin-backups/<Token>`。复制后在根目录比对源和副本的完整摘要，匹配后将副本摘要写入快照。请求绑定原数据根。新版本失败保留旧代码与快照，安排下次启动回退。工作副本通过快照校验后才写入 `restore-ready`，交换时保留新版数据为 `before-rollback`。中断重试核对阶段与实际数据摘要，不能只凭目录消失判成功 |
| 启用/禁用 | 保存待生效目标，未执行时可反向取消；不因切页或隐藏即时停掉运行实例 |
| 卸载 | 下次启动将代码移入 `.management/removed/<Token>` 后删除，保留数据和快照；墓碑防止旧目录被重新发现。删除失败可结束逻辑卸载，持久记录残留归属，稍后独立重试清理；原代码未移出时不能强行完成 |
| 历史版本清理 | 预览受管理、无待处理请求/待确认加载/管理错误，且本次发现为唯一当前版本、状态为 Loaded 或 Disabled 的插件；确认精确版本列表后批量保存 `CleanHistory` 请求。重启先移入 `.management/removed/<Token>` 再删除，全部完成后解除旧 `Recovery`；失败保留请求，执行前可取消 |
| 取消请求 | 安装/更新仅清理归属明确且未激活的暂存；回退/卸载须有明确的未交换阶段和一致现场才可取消。阶段未知的旧失败记录保守保留；已交换的失败回退可改为卸载，保留数据与恢复现场，不能直接恢复运行 |

重复请求、同版或较旧版本等状态冲突在管理锁内返回拒绝原因，保留既有请求，清理本次暂存；界面记录错误而不人为构造异常。损坏包、越界和真实 I/O 故障仍按异常处理。软件目录不可写时明确失败，不改装到 DataRoot。首版不热卸载、不在同进程内回退、不自动删除恢复快照。

卸载后的恢复现场不再作为可执行回退版本验证，迁移时原样保留。插件页“打开恢复文件”定位 `.plugin-backups`，各事务的 `snapshot.json` 记录所属插件/版本；同 ID 重装不删除旧现场，卸载日志另记具体目录。

[历史清理请求](../TractorTool.Core/Plugins/PluginHistoryCleanup.cs) 保存用户确认的版本清单。重启时由安装组件只移出已确认归属的旧程序，保留活动版本。旧 `Recovery` 指向的目录或清单被手动删除时，可通过清理解除该引用；未知的无清单目录不作为垃圾处理。预览与保存间重新核对发现结果、活动版本、回退及旧版本列表，防止确认范围扩大。回收区只递归删除列表内版本，根目录非递归删除，未知条目保留并报告失败。清理失败保留管理错误和重试请求，但不改变当前插件的正常加载规则。数据、快照和 Packages 均不联动删除；清理后重新发布依赖引用，仍无引用且无占用的包由用户另行清理。

## 3. 生命周期与任务

### 3.1 所有权

| 资源 | 结束条件 |
| --- | --- |
| 页面 | 成功离页后解除 UI 订阅、释放页面资源 |
| 有限任务及执行资源 | 完成、失败或明确取消；切页/托盘隐藏不影响任务 |
| 插件实例、常驻服务、托盘注册与服务作用域 | 插件停止/应用退出；不绑定页面可见性 |

每个插件只有一个清理任务：取消 → 等待初始化 → `StopAsync` → 等待常驻活动及取消回调 → `DisposeAsync`。并发退出共享该任务，禁止工作仍在运行时并发释放实例。阶段超过 3 秒记录超时并继续观察；插件间并行清理，插件宿主最多等待 9 秒，外层退出统一限时。

生命周期锁只登记状态、实例和共享任务；插件注册与清理回调在锁外执行，保留 UI 调用上下文。退出后不再发布 Loaded 或启动后台活动，注册中返回的资源仍由唯一清理任务回收。

### 3.2 任务状态

[公共任务服务](../TractorTool.Core/Tasks/BackgroundTaskService.cs) 管理 `Queued / Running / Cancelling / Succeeded / Failed / Cancelled / Interrupted`。`QueueBatchAsync` 先在后台持久化整批摘要，成功后任务才对列表可见并返回执行句柄。提交期间退出仍统计和停止这批工作，保存失败不发布任务。插件通过 `RunAsync` 决定顺序、并发、参数快照及批次失败策略，Core 不解析业务参数。

- 摘要包含 TaskId、PluginId、BatchId、名称、进度、时间和结果/错误，保存全部活动项及最近 100 条终态。文件损坏保留原件、阻止新执行并提供保存重试；重启把非终态标为 Interrupted，不自动续跑或删除用户输出。
- 回调在结果校验与提交后才正常返回；正常返回保留 Succeeded，迟到取消不得抹掉成功结果。清理失败仍是失败，不能伪装正常取消。
- 进度更新内存并合并 UI 通知，任务页复用行对象，插件入口变化时刷新跳转命令。磁盘日志仅记录阶段及每 10% 节点。日志页汇总所有插件任务，单项/整批取消按 PluginId 与 BatchId 限定；返回入口按所属插件路由，无页面时进入插件管理。标题栏不另设任务入口。

### 3.3 结构化日志与错误提醒

[AppLog](../TractorTool.Core/Logging/AppLog.cs) 保存序号、时间、级别、来源、消息和异常详情；旧无异常调用映射 INFO，有异常映射 ERROR，WARNING 显式指定，不根据文本猜级别。 日志写入仍按顺序同步落盘。内存快照和已读状态单独加锁，读取时无需等待磁盘写入。任务取消及收尾不依赖诊断日志写入成功。

- **内容**：记录插件生命周期/管理、依赖事务、任务阶段/结果及真实故障；普通导航和窗口隐藏/恢复不记录。用户取消与正常停止记 INFO，恢复中断记 WARNING；意外取消、超时和清理失败单独报错，不修改调试器过滤掩盖异常。
- **显示**：内存保留 300 条，旧上新下；虚拟化、稳定条目身份、筛选/复制/暂停及按需详情。基于滚动与集合事件跟随底部，上翻停止、回底恢复，无刷新定时器。INFO/WARNING/ERROR 用绿/黄/红及文字级别共同表达。
- **未读**：本次启动累计 ERROR 数减已读水位，不随内存淘汰或进入日志页清零。“已读”在锁内确认当时全部错误，包含筛选/暂停隐藏项；之后的新错继续显示导航数量角标。不跨模块合并故障。
- **落盘**：[LogFileWriter](../TractorTool.Core/Logging/LogFileWriter.cs) 沿写锁滚动，10 MiB/UTC 跨日分段，保留 14 天、最多 20 文件、总量目标 100 MiB；首次写入/滚动时检查，不定时扫描。单条最多 64 KiB，按完整 UTF-8 字符截短并标记。只清理 Logs 顶层精确命名的宿主旧文件，拒绝链接，保留当前段；清理失败警告并继续写，不承诺此时已满足上限。
- **故障**：磁盘写入失败在内存报告一次并保留提示，恢复后清除，不声称漏写已补齐。磁盘保留不影响内存与已读水位。常规更新使用事件；确有轮询时仅在实际启用后记录一次优化 WARNING，说明频率和退出条件。

### 3.4 托盘和退出

[TrayService](../TractorTool/Services/TrayService.cs) 拥有原生菜单，[PluginTrayMenu](../TractorTool/Services/PluginTrayMenu.cs) 管理插件回调和状态；宿主保留显示/退出，插件按名称分成一级子菜单。插件在注册期添加稳定 ID 的动作，随后通过句柄推送文字、启用和勾选状态，宿主调度到 UI，不轮询业务状态。

动作从 UI 线程开始，异步期间禁用该项；耗时工作必须异步，有限任务仍走任务服务。成功/失败写日志，只有菜单停止令牌已取消才将取消记为正常。停止时封闭动作和更新、取消并解绑菜单，等待在途动作后释放插件；注册失败回滚，注册返回的资源由 PluginHost 持有，Core 不引用 UI 类型。

应用采用显式退出生命周期，关闭主窗口仅隐藏；托盘失效时保留可见窗口与设置内退出入口。同一配置目录再次启动通过 [WindowsRestoreSignal](../TractorTool/Platform/WindowsRestoreSignal.cs) 恢复原窗口，不扩展为通用 IPC。

退出协调集中在同一个 App 类的 [App.Shutdown](../TractorTool/App.Shutdown.cs)，启动与服务组装仍在 App.axaml.cs。显式退出遇到活动任务时，请用户确认是否停止。决定退出后，宿主撤回显示中及排队的确认框，封闭新请求和写入，停止任务、插件与常驻服务。先发布共享完成任务再调用清理，重复退出及清理期间的重入等待同一操作；设置保存及异步清理共用 10 秒等待期。超时写日志，目录锁保留到进程结束。

[WindowsSessionShutdown](../TractorTool/Platform/WindowsSessionShutdown.cs) 在平台和主窗口创建后、插件装载前，通过同线程窗口枚举与原生 subclass 接管已有顶层窗口的会话消息，包含 Avalonia 接收关机通知的隐藏窗口。`WM_QUERYENDSESSION` 只同意查询，不停止服务；`WM_ENDSESSION(false)` 保持运行；确认结束会话才跳过用户确认并启动上述退出协调，启动阶段则取消并等待启动流程自行收尾。实际结束结果仍转发原窗口过程；适配器在窗口销毁或应用退出时解除，不使用框架私有成员或自编译包。

系统会话结束回调不会只排队后立即返回：它继续处理 UI 调度并对异步清理最多等待 4 秒，重复窗口通知不重复等待或启动清理。同步插件回调和文件系统阻塞不能被这个期限抢占，Windows 强制终止也不保证清理完成；未完成事务继续依靠已有持久记录恢复。真实关机/注销验收状态见开发台账。

各服务独立开始停止；同步清理或界面通知失败也须等待已开始的设置、迁移及插件管理操作。托盘释放异常不阻断最终关闭。部分启动失败复用同一清理任务，只使用已经建立的日志，不在迁移前创建写入者；初始化失败清除加载状态，托盘降级提示不覆盖失败原因。

<a id="packages"></a>

## 4. 外部依赖与进程管理

### 4.1 包管理

公开接口位于 [Contracts/Packages](../TractorTool.Contracts/Packages/IExternalPackageService.cs)，实现位于 [Core/Packages](../TractorTool.Core/Packages/ExternalPackageService.cs)，管理页面归宿主。私有 .NET 库随插件打包，共享 SDK 由宿主提供，可执行工具和独立原生运行库由包服务提供版本路径及使用保护。

工具和 DLL 共用以下 Core 实现。插件通过现有契约申请依赖，只有宿主服务能决定何时安装、发放租约或清理。

| 代码入口 | 职责 |
| --- | --- |
| [ExternalPackageService](../TractorTool.Core/Packages/ExternalPackageService.cs)、[申请与引用](../TractorTool.Core/Packages/PackageManagement.cs)、[声明与来源](../TractorTool.Core/Packages/PackageSources.cs) | 持有运行状态，合并请求、确认、登记操作、发布进度、管理租约和引用。移出目录前在同一把服务锁内复核引用和占用，递归删除在锁外执行。 |
| [DependencySourceCatalog](../TractorTool.Core/Packages/DependencySourceCatalog.cs) | 读取、校验、保存来源和检查准入。来源修改与安装登记共用服务锁，保存成功后更新内存。 |
| [PackageInstaller](../TractorTool.Core/Packages/PackageInstaller.cs) | 查询 GitHub 制品，下载并校验各归档，在暂存目录解压、检查入口或原生载荷并写入收据。只向服务报告阶段和进度。 |
| [PackageStorage](../TractorTool.Core/Packages/PackageStorage.cs) | 识别分类与旧目录，管理暂存、目录替换、修复中断恢复和回收。旧工具与语言环境争用 `uv` 或 `Node` 时先取对应分类锁，再取存储锁。 |
| [PackageReceipt](../TractorTool.Core/Packages/PackageReceipt.cs) | 读写 schema 1–4，分开判断目录归属与载荷可用性。发现时复用本次读取结果，申请租约时重新读取并校验内容，原生包替换或清理前再次核验归属。 |

工具包保留版本命令验证。原生运行库通过静态 PE 和完整文件校验，安装时不执行 DLL。Python 和 Node 共用[环境服务](../TractorTool.Core/Packages/Environments/ManagedEnvironmentService.cs)，由它合并确认和准备请求，管理引用、租约、取消和缓存维护。两种语言的安装与重建边界见 [7.3](#dependency-extension)，发布范围和当前验收见[开发台账](DEVELOPMENT.md#dependency-extension-plan)。

**来源配置**：不维护自有源。默认 GitHub/PyPI/npm，用户可添加公开 GitHub Enterprise API、PyPI Simple 索引、npm registry 或 HTTPS 文件目录；配置在 `<DataRoot>/Config/dependency-sources.json`，旧记录保持可读。插件声明按类型与规范化地址匹配来源；缺少时提示用户添加。列表不是镜像优先级，不自动换源、回退或改写插件锁文件。重复输入在添加表单就地提示并记录 Warning，真实保存失败记录 Error；配置损坏保留原件并阻止覆盖。

**下载范围**：原生归档使用 PyPI 或 HTTPS 文件来源：默认 PyPI 只接受 `files.pythonhosted.org`，自定义索引限定同源，文件目录限定同源及目录前缀。固定 URL 不接受认证、查询串或片段，最终重定向地址仍须符合声明来源；不承诺 HTTP 网络沙箱。来源表示获取渠道，不决定运行方式：从 PyPI 获取的原生归档仍按 DLL 包安装，不建立 Python 环境。语言环境的索引和锁文件约束见[接入规范](PLUGIN_DEVELOPMENT.md#dependency-kinds)。

**声明与解析**：插件清单的 id/version 指定包，`downloads` 按 RID 声明许可、类型和入口；旧 GitHub 仓库/tag/ZIP/SHA256 格式不变。API 1.11 原生包可改用 `archives`，每份固定 URL、SHA256 与精确“归档条目 → 安装相对路径”映射，格式见[接入规范](PLUGIN_DEVELOPMENT.md#native-archive-packages)。只有 GitHub 声明需要查询指定标签的 Release。归档声明直接校验已配置来源和固定下载地址。组合身份包含全部来源、归档摘要及映射，同版不可修改；旧包保持原摘要比较。模块选择、传递 DLL 集合与 ABI 验证归插件，Core 不读取业务准备脚本。同身份类型与入口契约必须一致，Windows 大小写别名冲突同时暂停清理。

同一工具或 DLL 的当前声明决定可用的下载资料。GitHub 解析按包、来源、仓库、标签和附件区分，发起共享确认的请求固定本次安装来源，后续同包申请复用确认和安装。待激活或可回退版本只为清理保留引用，不参与下载或修复选择。旧版工具收据缺少完整定义时，允许用匹配的回退清单核对摘要和入口，核验成功后按原有机制将 schema 1 收据补全为 schema 2，供后续离线复用和清理。

**申请事务**：`TryRequestAsync` → 校验声明/复用或查询 → 首次确认 → 下载校验 → 安全解压 → 按类型验证 → 写 receipt 并原子提交 → 校验已安装内容并返回租约。拒绝返回 null。旧 `AcquireAsync` 仅复用已装包，初始化不自动下载。工具和 DLL 的同包申请共享确认与安装。最后一名等待者在确认前取消时撤回弹窗，重试独立确认。确认后调用方取消仅结束自己的等待，设置页可停止共享下载。

GitHub 配方与实际 API 来源保存在同一不可变快照中；配方缓存复用、解析发布及确认后的安装登记都检查来源是否仍已配置，确认与安装使用同一份快照。移除来源阻止后续安装或修复，不取消已登记的安装事务，也不删除已装包；已装包通过完整校验后仍可离线复用，包括暂态读取失败后保留重验资格的包，不要求来源仍在列表中。移除插件引用不能绕过新安装的来源检查，旧收据保持兼容。

**校验边界**：API/下载/展开均有时间或体积上限；验证精确标签、唯一已上传附件、同仓库地址及可用的 GitHub digest，拒绝跨站/降级 API 重定向。下载后独立核对声明 SHA256；拒绝 ZIP 越界、链接、特殊文件、重名及大小写冲突。工具按受限参数向量探测版本，非零退出或选定输出截断即失败。原生入口须为匹配 Windows RID 的非 CLR DLL；[NativePackageIntegrity](../TractorTool.Core/Packages/NativePackageIntegrity.cs) 为全部载荷文件生成路径、长度和 SHA256 清单，每次取得租约复验文件集合及内容。宿主不执行 DLL、shell 或安装脚本；ABI、传递依赖搜索策略及业务能力由插件负责。校验值证明内容一致，不替代来源可信性。

**记录与恢复**：工具继续使用 schema 2 收据并兼容 schema 1；单 ZIP 原生包使用 schema 3，组合归档使用 schema 4。后者保存完整归档配方及组合摘要，两类原生记录均保存独立 `.package-files.json` 的 `ManifestHash`。取得租约复验载荷，离线复用不查来源；组合包修复可直接读取收据，仍须来源允许和目录归属验证。所有归档先下载、校验，再在 `Packages/.work` 按映射组合；目标禁止重复、大小写冲突、文件/目录冲突及保留记录占位，限额按全部归档累计。完整准备后沿用原目录替换事务，失败保留旧包，启动恢复未完成切换。未知归属文件保留。Packages 仍展示一条运行库，详情列出每份来源与摘要。

工具/DLL 在租约读取时发生暂态 I/O 或访问失败，保留本次已安装内容的完整重验资格，下次申请无需下载或再次安装确认；成功后才恢复 Ready。文件缺失、收据/清单错误和摘要不符撤销该资格，迟到的并发成功或暂态错误不得覆盖已确认的损坏。仅重验可离线进行，真实修复仍检查来源；DLL 进程期保护允许读验，仍禁止替换和删除。此资格只存在内存，不更改收据或插件接口。

**引用与清理**：[依赖引用](../TractorTool.Core/Plugins/PluginPackageReferences.cs)从持久清单和管理日志重建，包括禁用/失败、待激活及可回退版本。管理提交与引用同步受锁保护；记录不可读或管理日志的活动版本未被发现时暂停清理，不能视为零引用。排队与实际移出目录前均检查引用、请求预留、安装事务和运行租约；最终复查与移动在同一服务锁内完成，递归删除在锁外进行。资格变化时拒绝清理并保留原安装状态；卸载只解除生效后的引用，不联动删除包。插件作用域限定可申请依赖，退出封闭新操作并取消/等待在途工作，插件清理完成后回收遗漏租约。

Packages 将工具、Python、Node 重复报告的相同诊断行只显示一次，独立错误保留。单张依赖卡片优先显示本次操作错误，避免与服务重复报错。该依赖的阶段或错误内容变化时，卡片改用服务的最新状态。仅刷新引用或占用信息时保留本地提示。展示逻辑不改变清理资格。

**原生加载保护**：插件在第一次可能加载前调用 `RetainUntilProcessExit()`，包括可能部分成功后失败的调用。[NativePackageRetention](../TractorTool.Core/Packages/NativePackageRetention.cs) 按安装路径保存进程期占用，租约、插件作用域或服务 Dispose 均不解除；修复和删除同时检查普通租约与此占用。页面通过 `RetainedBy` 解释退出前不可维护的原因。插件负责原生句柄和搜索路径，不修改全局 PATH；框架不保证原生热卸载或同名 DLL 的进程内隔离。

### 4.2 进程服务

[IProcessRunner](../TractorTool.Contracts/Processes/IProcessRunner.cs) 接收绝对可执行路径和参数向量，不搜索 PATH、不执行 shell，默认工作目录为工具目录。[ProcessRunner](../TractorTool.Core/Processes/ProcessRunner.cs) 快照请求、处理双流/超时/取消，平台执行通过 `IProcessSession` 注入；每个插件拥有独立作用域。

API 1.9 的 `EnvironmentVariables` 只覆盖本次子进程：null 值删除继承变量，空字符串保留；请求在异步创建前复制并验证。Windows 按大小写无关规则合并、排序，使用 Unicode 环境块传给 `CreateProcessW`，不修改宿主全局环境。

Windows 的 [WindowsProcessSession](../TractorTool/Platform/WindowsProcessSession.cs) 在 `CreateProcessW` 创建时用 `PROC_THREAD_ATTRIBUTE_JOB_LIST` 绑定私有 Job，显式限制继承句柄并设置 KILL_ON_JOB_CLOSE；CRT 命令行转义只在此适配层。根进程结束、超时或取消均清理该 Job 的残留后代，不按进程名杀进程。

正常等待用 OS 通知；仅终止进程树时关联临时 IO 完成端口，在后台等待 Job 空树通知，取消可唤醒。原生通知等待计时上限为 3 秒，不代表整个退出流程的总时限。通知不保证送达，因此开始等待、空树通知和取消/截止时核对实际活动进程数；不定时轮询，也不在正常运行期间累积通知队列。确认退出后，ProcessRunner 另行限时等待双流自然读到 EOF，清理失败或管道超时才取消读取；清理失败作为错误报告，正常调用方取消仍保持取消语义。非 Windows 适配器尚未实现，明确报告不支持。

stdin 关闭为 EOF；stdout/stderr 并发排空并有界保留，超限返回截断标记而不中断读取。可选 stdout 回调顺序接收数据块，不保证完整行，也不受最终捕获上限限制；回调须快速返回，异常进入读取失败和清理路径。业务输出解析/进度与结果校验归插件。

返回原始退出码；调用方取消、超时、读取/清理故障分别处理，不能把清理失败报成正常取消。诊断关联所属插件，不记录参数和输出正文。工具租约必须覆盖进程退出及输出排空，页面离开不释放后台执行资源。

<a id="storage"></a>

## 5. 插件目录、数据目录与迁移

### 5.1 固定启动位置与可迁移数据

迁移成功后清理旧业务数据；默认位置保留必要的 bootstrap 与锁，继续定位自定义目录。确认自定义本地目录已删除时恢复默认根；具体启动顺序见 5.3，当前实现与验收见[开发台账](DEVELOPMENT.md#current-status)。

`AppRoot` 取实际应用目录，不能取工作目录；`PluginRoot` 固定在其下。默认 `DataRoot` 为 `%LOCALAPPDATA%/TractorTool`，用户可改为专用目录；`PackageRoot` 始终从 DataRoot 解析。

```text
<AppRoot>/
  Plugins/<PluginId>/<Version>/    # 代码、资源、私有依赖
  Plugins/.management/             # 活动选择、待处理请求、代码暂存
  Plugins/.installation.lock       # 安装目录独占锁

<DataRoot>/
  Config/                          # 宿主配置、依赖来源
  Packages/<PackageId>/<Version>/<RID>/
  Packages/DLL/<PackageId>/<Version>/<RID>/  # 独立原生运行库
  Packages/uv/Environments/<PluginId>/<Identity>/ # Python 原输入与环境代次
  Data/Plugins/<PluginId>/          # 插件配置及持久数据
  Data/tasks.json                  # 公共任务摘要
  Data/.plugin-backups/<Token>/    # 更新/回退快照
  Cache/                           # 可重建缓存
  Logs/                            # 宿主日志
```

固定 `%LOCALAPPDATA%/TractorTool/bootstrap.json` 只保存数据根指针、版本与迁移/重置收尾状态，不随业务数据搬迁，也不经公开 IAppPaths 暴露。`--profile-root <绝对路径>` 隔离测试启动位置与默认数据，不改变插件代码位置。用户输入/输出不属于缓存，不由清理功能删除。

上图为通用目录布局；`Packages/DLL`、`Packages/uv`、`Packages/Node` 按需创建并标记归属。语言环境的代次与迁移重建见[扩展目录约定](#dependency-extension-storage)，不用空目录冒充已安装能力。

配置采用带 `schemaVersion` 的 JSON，[JsonFileStore](../TractorTool.Core/Storage/JsonFileStore.cs) 按完整路径串行保存，同目录临时文件落盘后原子替换并备份。读取先探测属性，文件缺失时再核对父路径，仅正常缺失返回默认值；目录占位、祖先文件占位、访问故障、损坏或未知版本均报错，不能把坏管理状态作为空状态装载插件。保存失败保留原数据。内部位置以所属根下相对路径保存，用户路径保持原语义；格式升级通过模型迁移，不对所有 JSON 作字符串替换。目录缺失与不可访问分别处理，不以 `Directory.Exists=false` 授权重置。

### 5.2 切换数据根目录

[DataRootMigration](../TractorTool.Core/Storage/DataRootMigration.cs) 负责安排、取消、启动恢复、实例锁及 bootstrap 指针提交。宿主界面负责确认和进度。只接受本机新建或空的专用目标，拒绝卷根、源目标互含、与 bootstrap 或 Plugins 重叠以及链接和重解析路径。

| 环节 | 代码与职责 |
| --- | --- |
| 目标归属 | [MigrationTarget](../TractorTool.Core/Storage/MigrationTarget.cs) 核对请求标识、允许的根目录内容和临时文件，持久化迁移标记与清单。 |
| 复制与校验 | [MigrationFiles](../TractorTool.Core/Storage/MigrationFiles.cs) 按数据根或指定子目录清点文件，统一使用相对数据根的路径，复制持久数据并核对摘要。 |
| 语言环境 | [LanguageEnvironmentDataMigration](../TractorTool.Core/Storage/LanguageEnvironmentDataMigration.cs) 重建 Python、Node 环境，每完成一个只清点该环境子树并保存进度。提交前和旧根清理前仍复验完整目标。 |
| 提交后清理 | [MigrationSourceCleanup](../TractorTool.Core/Storage/MigrationSourceCleanup.cs) 复验目标和剩余源文件，按已保存的清单清理。只接受插件快照重绑或环境重建产生的已核验差异。 |

1. **安排**：设置将事务 ID、源/目标、AppRoot 和状态写入固定 bootstrap，下次启动执行；当前工作继续。插件有待重启变更或待加载结果时不可安排；安排后新增插件变更则先保留原根处理插件，再由用户重试迁移。
2. **准备/复制**：唯一 MainWindow 显示启动状态，后台取得启动、数据、安装及目标锁，读取已有外观；成功前不启动业务写入服务或插件。目标标记核对事务归属，仅复制 Config/Data/Packages/Logs，跳过 Cache、Packages/.work 和锁/启动文件，保留空目录及修改时间。临时文件落盘、SHA256 校验后无覆盖提交，最终核对两端清单；遍历和分块哈希均响应取消。只回收本事务的未完成临时文件，再检查剩余空间。
3. **提交**：复制及源根回退快照预检通过后，将源清理清单（相对路径、类型、大小、修改时间及各持久文件的目标 SHA256）持久化到目标归属 marker，再原子保存新 dataRoot/previousDataRoot；更新本安装的回退记录和新目录快照元数据。目标路径复用时，只在提交后清除源清单未包含的旧目标回退引用；已列入清单的快照缺失或损坏仍停止收尾，其他数据根记录保留。旧事务无清单时不推断记录已经失效。
4. **清理**：按 marker 清单核对旧 Config/Data/Packages/Logs/Cache，拒绝新增或大小/修改时间变化。每次启动先按已提交清单复验全部持久文件，包括上次已删除源文件对应的目标。合法重绑的快照元数据摘要先落盘，再删除剩余源文件；逐文件删除前再复验并持有目标只读句柄直到源文件删除完成。当前回退记录的 snapshot.json/.bak 由插件管理器核对，只允许重绑产生的 DataRoot 差异；未引用快照仍按字节校验。Cache/Packages/.work 未复制，清理只依赖源清单，不能检测同时保留大小和修改时间的缓存改写。未知根项、固定 bootstrap 和锁保留。清理全部成功后才清除请求，失败保留剩余源与请求。提交后重启也取得仍存在的源根锁；不承诺跨文件原子删除，已清理项不会重新创建。成功后同窗绑定业务模型。

| 失败位置 | 恢复方式 |
| --- | --- |
| 指针提交前 | 保留源和已复制目标；记录失败后从原根启动，不自动反复尝试。失败会话继续写新日志但暂停旧日志修剪，避免销毁迁移证据；下一次正常启动恢复保留策略。中断可续传一致文件，旧根继续使用造成冲突时拒绝覆盖，改用新的空目标；取消只清请求，不删目标 |
| 指针提交后 | 回退重绑或源清理未完成则停止启动，下次先完成，不回旧根加载插件；取消保留新指针与请求。保存报告失败也重新读落盘状态，避免错误路径覆盖已提交指针 |
| 清理时源文件变化、出现未登记文件或权限受阻 | 保留无法安全清理的内容与迁移请求，报错后下次重试，不扩大删除范围 |
| 旧版本已提交事务缺少清理清单 | 保留旧源，不探测或锁定旧源；仍验证目标归属并完成回退元数据收尾、清除迁移请求，正常启动并记录 Warning 提示确认后自行清理，不补造删除授权 |
| 旧清单有文件记录但无目标摘要 | 全部持久源文件仍在时，逐项比对后补齐摘要。若源文件已被清理，保留事务并提示从备份恢复缺失的证据。 |
| 固定记录不可安全读写、磁盘离线、权限拒绝或迁移中的数据根缺失 | 停止并显示原因，禁止用空配置继续 |

迁移不移动插件代码，不改用户输出路径，不递归删除旧根，目标归属标记保留。不可通过手改 bootstrap 或批量替换路径绕过收尾；需重建的运行环境另按其安装机制处理。

<a id="data-reset-recovery"></a>

### 5.3 自定义数据目录删除后恢复默认

[DataDirectories](../TractorTool.Core/Storage/DataDirectories.cs) 严格区分真实缺失与权限、离线、链接/文件占位，不用吞错的存在性判断授权重置。没有 Migration 且确认自定义本地目录缺失时，[AppPaths](../TractorTool.Core/Storage/AppPaths.cs) 仅返回默认根候选，不创建业务目录或提交指针；自定义根的实例锁只打开现有目录。网络目录不可用或未完迁移继续阻断，不触发恢复默认。启动定位主文件缺失但备份还在时也停止，由用户核对原数据位置后恢复定位。迁移安排与启动执行均拒绝 UNC 路径和映射网络盘。

重置在 bootstrap 和插件安装锁内完成，期间不启动业务写入者：

| 阶段 | 持久化与恢复边界 |
| --- | --- |
| 提交前 | 确认旧根缺失，清理默认根残留业务目录，再复查旧根未恢复；保留原根的插件恢复记录。失败后可恢复原目录并接续回退 |
| 提交点 | 原子保存默认指针及 `DataReset(Source, AppRoot)`；从此不因旧根恢复而切回 |
| 收尾 | 丢弃旧根及默认根关联的数据事务、Recovery 和失效加载状态，成功后移除标记。中断后仅由同一软件目录继续，不重复清理默认目录；其他根记录、安装选择、启停及已完成卸载记录保留 |
| 启动 | 收尾成功后才创建业务目录、加载插件并记录恢复默认 Warning |

人工恢复 bootstrap 备份须核对事务仍未完成，不能把已完成的迁移或重置记录覆盖回主文件。

数据重置与取消安装共用 [PluginInstallation](../TractorTool.Core/Plugins/PluginInstallation.cs) 的暂存清理逻辑。已移动但未激活的代码须核对归属，移回原 token 的暂存目录后再删除。管理器只在清理成功后清除 Pending，失败时保留重试入口。取消、卸载及共享删除统一严格探测目录，缺失分支再确认父路径；文件/链接占位和访问错误保留请求，不能提前提交卸载完成。Uninstall 与 CleanHistory 只操作安装代码，数据重置保留其 Pending 和错误状态，并免除 DataRoot 一致性约束，使清理可接续重试。此流程不增加 Contracts 或插件业务接口。

<a id="ui"></a>

## 6. 统一 UI

### 6.1 样式与资源

全局只加载 FluentAvaloniaTheme，以 RequestedThemeVariant 和动态资源统一浅色/深色/系统及主题色。

<a id="ui-style-ownership"></a>

| 归属 | 唯一职责 |
| --- | --- |
| [ThemeResources](../TractorTool.UI/Styles/ThemeResources.axaml)、[SharedStyles](../TractorTool.UI/Styles/SharedStyles.axaml)、公共 Controls | 共享颜色、文字、卡片、设置行、图标与页面呈现 |
| [ShellStyles](../TractorTool/Styles/ShellStyles.axaml)、[MainWindow](../TractorTool/Views/MainWindow.axaml) | 标题栏、导航、页头/正文边距及宿主滚动适配；私有选择器不是 SDK |
| 各 View 局部样式 | 单页分栏、密度与布局；消费公共资源，不注入全局主题、不引用其他页面私有样式 |

[App.axaml](../TractorTool/App.axaml) 只组装主题与上述样式。共享外观改现有定义，出现多个真实消费者再抽控件；Core/Contracts 不含 AXAML。后台通知切到 UI 更新状态，不在 UI 线程等待进程或大文件 I/O；集合保留稳定身份，退出页面解除订阅，长驻列表有界并按需虚拟化。

[Motion](../TractorTool.UI/Motion.cs) / [MotionStyles](../TractorTool.UI/Styles/MotionStyles.axaml) 统一动画偏好；关闭时覆盖并取消普通属性过渡，开启时恢复原值。第三方已开始的展开过渡仍自行结束，插件自建 Animation/Composition 须读取偏好并自行取消；不能暂停全局时钟冻结进度。具体尺寸、颜色和时长只在 AXAML/源码维护。

### 6.2 宿主与公共 UI 的实现

- **窗口/导航**：FAAppWindow 保留系统窗口按钮和命中测试，标题区行高与实际控件同源，显式标记原生拖动区；只放图标和名称。主导航为主页/插件页面，底部为日志/插件/设置，保留键盘、焦点及无障碍名称。
- **页面切换**：[PageHost](../TractorTool.UI/Controls/PageHost.cs) 只承载当前页，不缓存历史或订阅窗口返回事件。工厂返回未挂载页面，替换前触发可取消的 NavigatingFromEvent；成功才提交选择并释放旧页，取消保留原页。同步挂载/脱离故障重建容器以显示错误页，不兜底插件任意异步或渲染异常。宿主阻止重入和退出后建页。
- **主页面页头动效**：MainWindow 的宿主页头绑定当前 PageHost.Child 的 Opacity / RenderTransform，随正文同步更新；清理或恢复时 Child 可为空，绑定用 `?.` 短路，透明度回到 1、位移为空，重新建立呈现器后继续跟随。自带页头仍在插件页面内参与原动画。复用现有呈现器的状态，不增加动画时钟、插件接口或离页转发层；内层设置/日志页签保持自身导航范围。
- **页面文字渲染**：PageHost 统一设置 `TextHintingMode.None` / `BaselinePixelAlignment.Unaligned`，减少位移动画中的文字整像素跳变；固定 `TextRenderingMode.Antialias`，使合成层内外均用灰度抗锯齿。设置沿渲染树继承，静止后不切换模式；范围不含侧栏、标题栏及独立窗口。
- **页面淡入合成**：PageHost 设置 `RenderOptions.RequiresFullOpacityHandling=true`，由 Avalonia/Skia 临时合成后统一应用子树透明度。该选项不提高最终混合目标精度，也未消除本次末段闪动；保留原过渡参数，不管理快照或页面缓存。该选项沿子树生效，半透明内容会增加合成开销。渲染依赖继续使用官方包，不维护自编译 Avalonia/Skia 后端或定制 NuGet；精度诊断及等待官方修复的状态见[开发台账](DEVELOPMENT.md#current-status)。
- **设置导航**：SettingsPage.Parent 表达层级，面包屑与分类沿父链派生；软件/插件分组独立折叠，无插件设置时隐藏整组，窄窗改顶部分类选择。内层复用 PageHost，向当前子页转发离页取消；折叠不结束右侧页面，无第二套历史栈。
- **设置保存**：UI 立即应用外观，单个后台保存任务串行写不可变快照，期间只保留最新选择；旧写入不回放旧主题。失败提供重试，退出封闭新变更并等待队列，最后失败最多再试一次，受公共退出期限约束。
- **主页布局**　[HomeView](../TractorTool/Views/HomeView.axaml) 将管理和设置入口放在列表摘要旁，卡片直接展示插件图片，缺图时使用备用符号。版本和完整说明放在提示中。缩放只改变列数，保留卡片、焦点和导航命令。
- **插件入口**　启动时，[主页](../TractorTool/ViewModels/HomeViewModel.cs)逐个显示已就绪的工具。启动完成及管理操作结束后，[插件管理页](../TractorTool/ViewModels/PluginsViewModel.cs)将未筛选的完整列表同步到主页。搜索只影响管理页。主页复用安装记录、打开命令和图标，不重复扫描或提前创建页面。启用数量按加载结果统计，整卡打开首个普通页，无入口时显示原因并转插件管理。

页面创建/清理遵循 Loaded/Unloaded 与 IPluginPageLifetime，后台任务归服务生命周期。SDK 保留公开方法的二进制兼容，旧 FAFrame 专属导航事件需迁移到 PageHost；版本矩阵和插件接入只维护在插件规范。

<a id="icon-design"></a>

### 6.3 彩色标识与单色操作图标

彩色图片用于身份识别，单色 ToolIcon 用于操作并随主题变色。可选 IconPath 仅指插件包内 PNG，[NavigationIconStore](../TractorTool/Services/NavigationIconStore.cs) 校验边界/体积/尺寸后解码，成功与失败都缓存；坏图回退符号，不阻止页面。网络、绝对路径和包外资源不接受。

[MainWindow](../TractorTool/Views/MainWindow.axaml) 在主页、日志、插件管理和设置的页头复用当前导航项的图片和备用符号。插件工具页和错误页不为图标留位。主页卡片、导航与插件管理共用插件图片，ToolIcon/SettingRow 只负责呈现。缓存直到窗口关闭后释放，隐藏或等待插件退出时不得提前释放。素材与许可见 [Artwork](../Artwork/README.md) / [第三方声明](../THIRD-PARTY-NOTICES.md)。

<a id="ui-reference"></a>

UI 选型、参考源码与历史比较归[参考调研](PROJECT_HISTORY.md#ui-reference)，不在架构中维护第二套版本和实施记录。

## 7. 发布与后续扩展

### 7.1 产品版本和应用图标

产品默认 Version 来自 [Directory.Build.props](../Directory.Build.props)，构建参数可覆盖；[AppInfo](../TractorTool/Services/AppInfo.cs) 从宿主程序集读取，同供关于页和日志。插件协议版本与 SDK 程序集身份独立，不随产品版本自动改变。应用、EXE 和托盘图标由同一母版生成，普通构建使用入库资源，不联网生成。

### 7.2 发布边界

动态插件宿主采用 Windows x64 自包含目录。本地与 [CI](../.github/workflows/distribution.yml) 共用 [Build-Distribution](../scripts/Build-Distribution.ps1)，先发布宿主，再引用该 SDK 独立构建插件、核对宿主文件哈希并组包。分发校验从随包插件的下载声明识别外部工具，按包 ID、版本和平台关联消费者，按 SHA‑256 识别下载归档。宿主数据目录、测试夹具和已下载工具均排除在分发之外。动态装载要求保留完整的运行时程序集，构建保持目录布局并关闭 Native AOT 和裁剪。

随包插件从仓库 `Plugins` 一级子目录自动发现，以同目录 `plugin.json` 和唯一 `.csproj` 识别，不维护额外名单或按名称/数量写分支；预检后从各插件清单取得身份，构建结果写入 `release.json.plugins`。产物校验和安装器消费本次快照，不依赖后来修改的源码目录；扫描边界见[脚本说明](../scripts/README.md#随包插件自动识别)。

单插件发布直接调用 [Build-Plugin](../scripts/Build-Plugin.ps1)，按终端选择或明确的工程路径构建。菜单只读取候选名称，完整预检仅针对所选插件。未指定 SDK 时先发布当前源码的纯宿主，明确指定的发布 SDK 可单独复用。单插件发布不触发整包、安装器或框架回归。

发现、独立构建和成品校验共用 [PowerShell 清单预检](../scripts/Read-PluginManifest.ps1)。独立打包在收集许可后与整包共用 [ZIP 验包规则](../scripts/PluginPackagePolicy.ps1)，不加载 Core 或插件程序集。宿主和脚本使用[同一份独立插件清单](../tests/IndependentPlugin/plugin.json)生成正反用例，核对读取边界。完整安装与加载校验仍归 Core。

[宿主文件清单](../scripts/DistributionFiles.ps1)比较构建前后的全部相对路径及 SHA256。整包复用生成 `files.json` 的清点结果，另核对发布元数据和每个随包插件的独立 ZIP。离屏检查仅允许新增预先清点的机制插件文件。

自有代码采用 [MPL-2.0](../LICENSE)。[宿主工程](../TractorTool/TractorTool.csproj)和 [Build-Plugin](../scripts/Build-Plugin.ps1) 分别将同一份许可与[源码说明](../TractorTool-SOURCE.txt)放入宿主和官方插件根目录。完整分发在 `release.json.projectLicense` 声明 `MPL-2.0`。安装器从已校验的 ZIP 取得材料，升级仍保留用户已有的插件。许可检查属于分发流程，不改变插件 API 或旧插件的安装与加载条件。

宿主第三方许可按实际还原和发布依赖收集，材料缺失即失败。插件打包自动补齐实际随包的 MVVM 许可并保留作者提供的 Licenses，其他私有库许可由作者维护，详见[脚本边界](../scripts/README.md#插件打包的现有适用范围)。

本地与 CI 通过 `Build-Distribution -Kind installer` 请求安装包，由脚本准备编译器或复用指定的 ISCC。分发和安装器共用 `SHA256SUMS` 生成逻辑。[Verify-Distribution](../scripts/Verify-Distribution.ps1) 分别核对安装器输入、合并后的成品和发布作业下载的附件。安装器及元数据须成对匹配源 ZIP。静态检查不能代替运行验收，ZIP 仅解压到新目录。

[Build-Installer](../scripts/Build-Installer.ps1) 从已校验 ZIP 快照生成精确文件列表。安装器在写入第一个宿主文件前，记录源 ZIP 摘要及是否需要初始化 Plugins。同一安装器重跑可继续首次安装；保留 Plugins 的安装亦沿用原选择。`.plugin-seed` 在收尾前阻止宿主启动。安装器拒绝接管无关目录、链接及数字版本降级。卸载保留插件和应用数据。

[WindowsMaintenance](../TractorTool/Platform/WindowsMaintenance.cs) 与安装器共享启动/维护互斥及存活信号，应用运行时拒绝维护，不强停任务、不轮询；当前保护限同一 Windows 会话。安装器只接受匹配维护协议的宿主包，平台实现不进入 Core/Contracts。

CI 普通构建只读。标签流程校验版本、提交、干净状态及产物后，由独立写权限作业上传附件并公开 Release。预发行标签单独标记，正式版由 GitHub 选择 Latest。工具版本、命令和失败恢复见[脚本说明](../scripts/README.md)及[发布入口](../README.md#github-release)。

<a id="python-dependencies"></a>
<a id="dependency-extension"></a>

### 7.3 外部依赖扩展

当前源码接入独立原生运行库、uv/Python 和 pnpm/Node。保留 Core 实现、Contracts 公共契约、宿主统一交互的分层；不自研依赖求解器，不引入 Pixi/mise 或通用脚本平台。原生包事务见 [4.1](#41-包管理)，当前验收归[开发台账](DEVELOPMENT.md#dependency-extension-plan)，选型与实施证据归 [E146](PROJECT_HISTORY.md#evidence-dependency-extension-plan)、[E148](PROJECT_HISTORY.md#evidence-python-environments)、[E150](PROJECT_HISTORY.md#evidence-node-environments)。旧 `python-dependencies` 锚点保留。

**来源与安装方式分开。** GitHub Releases、PyPI/兼容索引、npm registry、HTTPS 文件目录是获取渠道；归档校验展开、uv 环境同步、pnpm 依赖安装是不同操作。来源配置变更不改变已装版本或重写插件锁。Python 只接受单个已配置索引；默认 PyPI 允许 `files.pythonhosted.org` 文件域，自定义索引的锁定下载地址须同主机，均需 HTTPS 与 SHA256。Node 限定单个已配置 registry，锁中只接受附完整性摘要的普通 registry 包，不接受显式 tarball 或外部来源。这是输入和安装配置策略，不承诺 HTTP 重定向的网络沙箱。

| 接入 | 插件交付 | 工具与宿主的职责 |
| --- | --- | --- |
| 独立原生运行库 | 固定版本、平台、摘要、许可和完整布局的发布包 | 框架下载并验证完整交付文件集合，保存可复核清单；插件按返回路径加载，负责 ABI 与业务能力验证 |
| uv / Python | `pythonEnvironments` 声明、带 SHA256 的 `pyproject.toml` / `uv.lock` 和业务代码 | 固定 uv/CPython 创建独立环境；宿主保存原输入、确认、安装记录与占用，插件通过环境租约运行 |
| pnpm / Node | `nodeEnvironments` 声明、带 SHA256 的 `package.json` / `pnpm-lock.yaml` 和已构建运行入口 | 固定 Node/pnpm 按锁安装；宿主保存原输入并管理整体环境，插件通过环境租约运行 |

[Python 安装器](../TractorTool.Core/Packages/Python/PythonEnvironmentInstaller.cs)和 [Node 安装器](../TractorTool.Core/Packages/Node/NodeEnvironmentInstaller.cs) 先校验各自输入，再使用[共享安装流程](../TractorTool.Core/Packages/Environments/EnvironmentInstaller.cs) 登记新环境目录。语言安装器执行工具命令并复核锁文件，共享流程生成文件清单、核对归属记录，在提交前响应取消。准备失败只清理本次登记的未发布目录。开始保存新记录后，若无法确认是否已提交，保留文件交给恢复流程。旧环境只在新记录提交成功后清理。

[环境存储](../TractorTool.Core/Packages/Environments/EnvironmentStorage.cs) 管理目录标记、安装记录和文件完整性。[单个环境迁移](../TractorTool.Core/Packages/Environments/ManagedEnvironmentMigration.cs) 在重建前核对已复制的内容，目标已就绪时先处理未完成的准备记录并重新核验。跨语言的清单与进度由[数据根迁移](../TractorTool.Core/Storage/LanguageEnvironmentDataMigration.cs)统一协调。

每次发放 Python 或 Node 环境租约前，宿主都复验当前环境的完整文件清单。按目录枚举时拒绝链接和重解析点，打开文件前复查路径及其祖先。单次扫描最多并发读取 8 个文件，逐个计算 SHA256，最后按相对路径的序数排序。文件大小和修改时间相同也要校验内容。

Python 当前支持 Windows x64，工具链由 [PythonEnvironmentDefinitions](../TractorTool.Core/Packages/Python/PythonEnvironmentDefinitions.cs) 固定：uv 官方 ZIP 经宿主 SHA256 校验，CPython 由该 uv 的上游下载清单与固定构建号准备。首次申请前确认，安装在私有目录，不依赖系统 Python、不注册解释器或修改全局 PATH。工具链版本及清单字段集中见[插件规范](PLUGIN_DEVELOPMENT.md#python-environments)。

**Python 准备链**：核对插件输入摘要 → 保存原始快照 → 使用受管 Python 的 `tomllib` 解析受限配置 → 检查来源与 wheel 摘要 → `uv lock --check --offline` 核对项目/锁一致 → 冻结同步 → 校验解释器、隔离配置、依赖一致性及完整文件集合 → 发布环境记录。项目本身不安装，禁用本地/VCS/直接地址依赖、构建、依赖组及安装钩子；清除影响安装的继承变量，不读取用户 uv 配置。

**调用链**：`TryRequestPythonAsync` 返回当前插件声明环境的租约；`lease.RunAsync` 只运行该环境解释器，追加 `-I -B -X utf8`、清除外部 Python/uv 配置变量，并沿用插件作用域的进程树取消/输出排空。即使调用方提前释放租约，运行中的进程仍占用环境。业务代码与输出归插件，不能写入安装目录；隔离模式的模块导入约束见接入规范。可信插件仍非安全沙箱，声明和输入校验不代表恶意代码隔离。

**Node 准备链**：使用 YamlDotNet 解析受限单项目锁、检查来源和完整性摘要 → 固定 Node Windows x64 ZIP 与 pnpm tgz 经 SHA256 校验 → Node 随附的 node-semver 校验版本及约束 → frozen 安装 → 复核原始输入未变 → 完整文件清单 → 发布代次。禁用生命周期脚本和 pnpmfile，隔离继承配置、用户 rc、包管理器自动切换和全局搜索路径。固定工具链及字段见 [Node 接入](PLUGIN_DEVELOPMENT.md#node-environments)。

**Node 调用链**：API 1.10 `TryRequestNodeAsync` 返回插件私有租约；`RunAsync` 只运行该租约的 Node，保护到所属进程树清理完成。插件代码留在插件包，显式通过环境 `package.json` 的 `createRequire` 导入包，不靠工作目录或 NODE_PATH 猜模块路径。库的业务行为及输出校验仍归插件。

<a id="dependency-extension-storage"></a>

#### 分类目录与所有权

分类名称固定为 `uv`、`Node`、`DLL`；内层布局由宿主组织，插件不得拼接或跨启动持久化绝对安装路径：

```text
<DataRoot>/
  Packages/
    <PackageId>/<Version>/<RID>/   # 既有可执行工具的兼容布局
    DLL/
      .native-packages            # 分类归属标记，与旧名为 DLL 的工具包区分
      <PackageId>/<Version>/<RID>/ # 原生载荷、receipt.json、.package-files.json
    .work/                        # 当前便携包下载及安装暂存
    uv/
      .python-packages            # 分类归属标记，与旧名为 uv 的工具包区分
      Environments/<PluginId>/<Identity>/
        .owner / environment.json # 原始输入、工具链身份与当前代次记录
        <Generation>.files.json   # 代次完整文件摘要，保留到载荷清理完成
        <Generation>/             # 最终位置创建，不在安装后改名
          inputs/                 # 原 pyproject.toml / uv.lock
          uv/ / python/ / environment/ # 自足工具链与 venv
          .owner                  # 代次归属
    Node/
      .node-packages              # 分类归属；其余代次布局与 uv 相同
      Environments/<PluginId>/<Identity>/<Generation>/
        node/ / pnpm/             # 固定工具链，原始许可随上游包保留
        environment/              # 原 package.json、锁与 node_modules
        config/                   # 宿主生成的私有安装配置
  Cache/uv/                       # uv 安装缓存；环境使用 copy 模式，不依赖缓存文件
  Cache/uv-work/                  # 空目录准备与已移出环境的清理暂存
  Cache/Node/                     # pnpm store 与元数据；copy 模式不被环境引用
  Cache/Node-work/                # 空目录准备与移出环境的清理暂存
  Config/dependency-sources.json  # 来源配置，扩展时兼容旧格式
  Data/Plugins/<PluginId>/        # 业务数据，依赖修复和清理不得删除
```

目录按接入方式而非下载网站分类：来自 GitHub 的 uv 仍归 `uv`；Python/npm 包自带的 DLL 留在其环境中，不抽走放入 `DLL`。私有托管 DLL 仍随插件代码交付。缓存、下载暂存、已安装代次和业务数据分别记录所有权；业务数据不能写入可重建环境。已装环境必须自足，或将其直接依赖的共享内容纳入安装资产保护，不能因名为缓存就允许删除仍被环境引用的文件。

既有工具路径、声明与收据保持兼容，不在升级时强行搬迁。新分类的扫描、身份和清理须与旧 `PackageId` 分离；遇到旧包或未知目录已占用 `uv`/`Node`/`DLL`（含 Windows 大小写别名），保留原件并报告冲突，不覆盖、不误判为新分类。只有需要新能力的插件声明新的最低接口版本，旧插件不因缺省新增字段被要求改写。

三类目录分别使用 `.native-packages` / `.python-packages` / `.node-packages` 标记，只接管不存在或空目录；旧同名工具和未知内容保留，标记损坏暂停维护。运行库来自 GitHub 仍归 `DLL`；没有独立 DLL 缓存功能，不预建 `Cache/DLL`。语言环境每代自带运行时和包管理器，磁盘占用较共享工具链更大，但不把未引用缓存当作正在使用的运行时删除。Node 使用 pnpm `hoisted + copy`，已装环境仍拒绝链接。

pnpm 的缓存项目登记是单独的元数据：仅在归属明确的 Node 缓存内，接受 `store/v10/projects/<路径摘要>` 指向同数据根、合法插件/身份/代次的 `environment` 目录链接；按固定 pnpm 规则核对目标路径摘要，不读取目标内容，也不要求旧代次仍存在。复用缓存时视为终端条目；清缓存、迁移提交前及默认数据重置前，先校验完整缓存树，再复核并非递归解除登记。其他链接沿用原保护。迁移失败保留业务数据和环境，但已解除的可重建登记不复原；提交后的迁移清理仍严格遵循原清单。

#### 环境身份、引用与维护

- **安装记录保留创建版本。** 磁盘身份仍包含创建环境的插件版本，目录、归属标记、迁移和修复沿用原记录。工具链随代次保存，修复创建新代次，失败保留旧代次。
- **同一插件可跨版本复用。** [环境服务](../TractorTool.Core/Packages/Environments/ManagedEnvironmentService.cs)按语言、插件 ID、环境 ID、项目和锁文件原文、来源、运行时、平台及工具链匹配。插件版本、名称和说明不影响复用。多个旧副本匹配时，依次优先选择已就绪、可重验、需准备的副本，同等状态优先选择创建时插件版本较高的一份。申请、引用展示和清理复查使用同一规则，发放租约前仍完整校验。其他副本可在无引用、无占用后手动清理。
- **重建资料随环境保留。** 宿主管理记录保存通过校验的原清单、锁文件、必要安装配置及来源/安装身份，不能只有摘要或指向插件代码的路径；修复和迁移不得借用新版插件的锁。原插件卸载后仍保留这些资料和所需工具链引用，直到用户清理环境，避免安装目录还在却无法重建。
- **公共输入与下载共用实现。** 项目和锁文件按原始字节验证大小、UTF-8 与 SHA256，保持环境身份稳定；工具链下载的期限覆盖响应头、正文及写入，超时和用户取消分别处理。
- **两类提交方式分别处理。** 便携归档使用暂存、完整校验及目录提交；Python/Node 直接在最终代次位置创建，验证成功后发布 `environment.json`，不改名已安装环境。共享 [EnvironmentStorage](../TractorTool.Core/Packages/Environments/EnvironmentStorage.cs) 保留 Python 原记录格式。完整文件清单支持离线复核；未知归属、链接或异常内容保留，不能当作零引用垃圾删除。
- **读取失败不等于需要重装。** 暂时 I/O 或访问失败保留现有代次，下次申请重新做完整校验，成功才恢复 Ready；文件缺失或摘要不符仍需修复确认。并发读取错误不能覆盖已确认的损坏诊断，不用时间戳缓存跳过摘要检查。
- **启动按记录隔离故障。** 先验证分类及身份目录结构、归属和链接，再逐身份读取记录。单个记录缺失或损坏只隔离该环境，页面和日志保留具体目录诊断；其余健康环境仍可使用和安全维护。坏环境不登记为可清理条目，也不能通过申请覆盖；恢复正确记录后重启重新读取。未知目录、归属异常或链接等结构故障仍停止整个分类；数据迁移继续严格读取全部记录，不跳过坏环境提交迁移。
- **卸载可中断恢复。** 移出语言环境前持久化删除意图，记录保留到暂存目录清完；自动恢复核对剩余文件的原清单和摘要，允许已删除项，保留后来改写的内容及缺少证据的准备代次。
- **引用覆盖完整运行条件。** 持久引用包含禁用、失败、待激活及可回退插件；运行租约覆盖环境、运行时和所属进程直至退出及输出排空。卸载插件只解除引用，用户主动清理；损坏或无法确认归属的记录不能按零引用处理。
- **原生库增加进程期保护。** 第一次可能加载 DLL 前登记，部分加载失败也保留；页面关闭、插件停止或普通租约释放不能解除。修复与删除均检查，进程结束后才可处理，不承诺原生库热卸载或同名 DLL 的进程内隔离。
- **维护使用统一页面。** Packages 分外部工具、DLL、Python、Node，展示整体环境的来源、版本、占用、引用、阶段、取消、修复及安全清理；不逐包维护语言间接依赖。搜索与批量清理限定当前分类，缓存按钮也归所属分类。Python/Node 缓存维护各自与安装互斥；只处理归属明确的缓存，不影响 copy 模式环境、插件业务数据或其他语言缓存。缓存不迁移，不递归链接删除外部目标。

共享下载确认由当前等待者共同持有，最后一名等待者取消即结束本次确认；新请求等待旧准备退出后重新申请，不继承旧失败。设置直接发起的安装保持独立取消权。Python 缓存优先由已验证的 uv 清理，无可用工具链时仅删除已确认归属的下载缓存；Node 直接清理该缓存，不为此扫描全部已装载荷。

#### 迁移与故障恢复

继续在显式退出后的下次启动迁移，成功前不启动插件。当前原生运行库是自足的便携载荷，连同分类标记、收据和文件清单沿用 Packages 子树复制校验，不热迁移已加载 DLL。插件不得把运行库内路径作为跨启动有效的绝对路径持久化，重启后重新申请。

Python/Node 共用 [ManagedEnvironmentMigration](../TractorTool.Core/Packages/Environments/ManagedEnvironmentMigration.cs)，在目标最终代次按保留的原锁与固定工具链重建，全部验证后才提交新数据根；插件已卸载也能使用已存输入。源/目标清单分别保存，重建产生的新绝对路径不伪装成逐字节复制一致；其余数据仍按原复制与 hash 校验。重试时旧持久文件仍须匹配原证据；新增普通文件（包括失败启动日志）通过原无覆盖复制事务补入清单，可丢弃缓存重新取清单。重建区域不按普通复制重写，源改写/缺失或目标冲突继续阻断。中断按目标记录复验已完成代次，来源不允许、下载失败或目标异常均保留源数据；旧仅 Python 的迁移记录仍可恢复。

重建可能重新下载，不能把已安装环境可离线使用等同于迁移可离线完成。切换后清理须复验目标、源归属与源未变化，按记录恢复中断，不扩大删除范围。Python/Node 均保持无重解析点的持久布局，不放宽全局链接检查。自定义数据根确实删除后的默认初始化、权限/离线故障不重置及固定 bootstrap 规则继续遵守[第 5 节](#storage)。

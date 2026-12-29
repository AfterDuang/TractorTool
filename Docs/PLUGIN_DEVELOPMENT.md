# 插件开发规范

本文是所有 TractorTool 插件共同遵守的接入规范；具体业务需求和内部设计写在 [Docs/Plugins](Plugins)，当前进度与验收状态只写 [开发与验收](DEVELOPMENT.md)，历史执行详情归 [项目历史](PROJECT_HISTORY.md)。装载实现和公共服务的设计依据见 [软件架构](ARCHITECTURE.md)。

## 1. SDK 能力与依赖边界

当前公共代码以 [PluginContracts.cs](../TractorTool.Contracts/PluginContracts.cs) 和 [PluginUi.cs](../TractorTool.UI/PluginUi.cs) 为准：

| 能力 | 当前公开入口 | 边界 |
| --- | --- | --- |
| 插件实例 | `IPlugin`、`PluginContext` | 初始化、停止、释放；上下文提供路径、设置、日志和停止令牌 |
| 页面与设置页 | `IPluginUiModule`、`IPluginPageRegistry` | 工厂注册 Avalonia Control，不要求继承宿主 VM |
| 托盘菜单 | `IPluginTrayModule`、`IPluginTrayMenu`、`IPluginTrayItem` | UI API 1.5；可选注册快捷动作并推送状态，菜单由插件生命周期持有 |
| 常驻活动 | `IPluginBackgroundService` | 按插件生命周期运行，与页面显示独立 |
| 页面离开 | `IPluginPageLifetime` | 只清理页面订阅和显示资源 |
| 路径、设置、日志 | `IAppPaths`、`IPluginSettingsStore`、`IVersionedSettings`、`IAppLog` | 按稳定 PluginId 使用宿主提供的服务 |
| 工具进程 | `IProcessRunner`、`ProcessRequest`、`ProcessResult` | API 1.1 执行，API 1.5 可选 stdout 实时数据块；上下文按插件生命周期提供，当前 Windows 10+ 适配 |
| 外部工具 | `IExternalPackageService`、`IPackageLease` | API 1.2 查询/取得已装版本，API 1.4 TryRequestAsync 申请缺失包；确认、下载与安装统一由宿主处理 |
| 有限任务 | `IBackgroundTaskService`、`IBackgroundTask` | API 1.6；上下文 Tasks 按插件生命周期绑定，持久化公共摘要和取消；业务负责参数、执行顺序、校验与结果提交 |

插件只依赖公开 Contracts/UI 及自己的私有依赖，不引用 TractorTool 应用工程或 TractorTool.Core。Contracts 不依赖 Avalonia/Windows；UI 负责 Avalonia 页面和共享控件。平台专属能力放在对应插件或适配层。

宿主不得通过静态项目引用绑定具体插件。所有插件按同一 SDK 独立构建和加载；[独立测试插件](../tests/IndependentPlugin/ProbePlugin.cs) 只验证机制，不替代正式业务。

<a id="source-organization"></a>

### 1.1 源码组织与职责

以下为可选的职责布局，具体目录由插件决定。宿主按清单和公开接口加载，不按 `Views`、`ViewModels` 等目录扫描注册；小插件无需套齐所有目录。

```text
TractorTool.Plugins.Example/
├─ ExamplePlugin.cs              入口：初始化、页面/托盘注册和停止清理
├─ Configuration/               配置模型、保存格式与校验
├─ Processing/                  业务处理与外部接口适配，按业务命名
├─ ViewModels/                  页面状态、命令和操作协调
├─ Views/                       AXAML、同名后台代码及显示转换
├─ Assets/                      图标等静态资源（需要时）
├─ Licenses/                    第三方许可原文（使用第三方依赖时）
├─ NOTICE.md                    依赖及素材来源说明
├─ README.md                    职责目录、阅读顺序和开发入口
├─ plugin.json                  插件身份、入口、兼容性与外部依赖声明
└─ TractorTool.Plugins.Example.csproj
```

业务目录按用途命名。从 `plugin.json` 和入口类读起，再跟到模型、业务实现和页面；最小接入见 [IndependentPlugin](../tests/IndependentPlugin/ProbePlugin.cs)，交付见[独立构建与打包](#6-开发构建与安装验证)。

| 修改内容 | 建议落点与边界 |
| --- | --- |
| 接入宿主 | 入口类组装插件、注册页面/托盘、转发生命周期；业务计算放对应实现 |
| 配置和持久数据 | `Configuration/` 保存模型、默认值、schema 与校验；读写复用宿主设置/路径服务，不写进插件安装目录 |
| 业务、采集和平台接口 | 按业务命名，如 `Sampling/`、`Processing/`；负责输入、执行和结果，不依赖宿主/Core 实现或具体页面控件 |
| 页面状态和交互 | `ViewModels/` 协调命令、编辑状态和业务结果；不让一个模型包揽配置、底层 I/O 和全部显示规则 |
| 布局和显示 | `Views/` 放 AXAML、同名 `.axaml.cs` 及显示转换，复用公共控件/主题；插件内部确有重复时再提取共用组件 |

按职责与实际复用拆分，不因文件变长就堆叠 `partial`，也不为目录对称增加空接口、服务层或新工程。`partial` 只拆同一个类型的代码，不改变所有权或生命周期；页面、任务和常驻活动仍按第 4 节分别管理。

移动文件时核对命名空间、AXAML `x:Class`、资源路径和工程包含项，不机械改名；插件 ID、入口类型、程序集身份及配置键不应因目录整理而变化。源码布局不等于第 3 节的 ZIP/运行目录；配置与下载工具仍使用宿主提供的数据位置。

插件自己的 README 用于源码导航：说明职责目录、从哪里开始读、不同修改应落在哪个文件，并链接 SDK/构建入口及业务设计文档。具体业务与验收方法放 `Docs/Plugins`，当前进度和结果仍只维护在开发台账，避免复制两套状态。

插件开发发现必须修改宿主、Core、Contracts 或公共 UI 时，先停下该项改动，说明能力缺口、原因与影响，交由用户安排架构侧分析；不能以整理插件或继续开发为由直接扩展框架。

## 2. 插件清单与兼容性

每个版本目录根部包含 `plugin.json`。当前格式以 [清单校验器](../TractorTool.Core/Plugins/PluginManifest.cs) 和 [真实示例清单](../tests/IndependentPlugin/plugin.json) 为准。

| 字段 | 当前要求 |
| --- | --- |
| `schemaVersion` | 1 |
| `id` | 稳定 PluginId，通过路径标识校验；必须与插件目录名称一致，不能使用可变显示名称 |
| `name` | 非空显示名称 |
| `version` | 三段数字版本，与版本目录一致；当前不接受预发布后缀 |
| `entryAssembly` | 包内 DLL 相对路径，禁止绝对路径、越界及路径中的链接/重解析点 |
| `entryType` | 非空入口类型全名；入口是可实例化的 IPlugin，提供无参构造函数 |
| `apiVersion` | 宿主 2.0.0 提供 1.11，仍接受 1.0–1.10；Processes 从 1.1 提供，Packages 查询/租约从 1.2 提供，RequestAsync 要求 1.3，TryRequestAsync 要求 1.4，stdout 回调要求 1.5，Tasks 要求 1.6，显式日志级别要求 1.7，独立原生运行库要求 1.8，Python 环境及子进程环境覆盖要求 1.9，Node 环境要求 1.10，原生归档组合要求 1.11。历史 1.1.0 宿主不支持 API 1.8–1.11 |
| `uiApiVersion` | 声明插件所需的最低 UI API。宿主 1.1.0 起接受 1.0–1.6，2.0.0 保持不变；托盘菜单从 1.5 提供，携带宿主未提供的私有 `Avalonia.*` 扩展需声明 1.6 |
| `avaloniaVersion` | 精确匹配 12.1.6 |
| `supportedPlatforms` | 非空 OS/RID 列表，与宿主 OS 或 RID 匹配后才加载 |
| `dependencies` | 可省略或写 `[]`，不能为 `null`。最多 32 个不重复的 id/三段 version。在 `downloads` 按 RID 提供 GitHub 安装资料，API 1.11 原生运行库也可使用[归档组合](#native-archive-packages)声明。旧 id/version 清单仍可复用已装包 |
| `description`、`author` | 可选展示信息 |

图标枚举/说明元数据从 UI API 1.1 提供；使用 `IconPath` 或控件 `ImageSource` 的插件声明 1.2。UI API 1.3 允许 PluginPageOptions.UsesCustomHeader=true，由插件自己提供标题和局部功能切换，宿主收起默认标题并让出整页视口；只对导航页生效，设置页仍由设置容器组织。默认 false 保留旧布局。保留 PluginPageOptions 的原两参数构造函数和旧注册签名，不要求旧插件为缺省符号重新构建；旧 DLL 的实际加载仍需兼容回归。应用产品版本不是插件 API 版本，也不是插件自身版本；不能把三者一起自动升版。

上述 API 兼容以 Avalonia 基线匹配为前提，包括补丁版本；共享程序集装载还会核对实际 AssemblyVersion。升级宿主 Avalonia 时，插件须同步编译引用和清单，引用新发布 SDK 重新打包，不能只修改旧 ZIP 的清单。向已有安装发布时增加插件自身版本，先启动新宿主，再安装匹配的新插件 ZIP 并显式退出重启；旧宿主拒绝新基线包，新宿主也拒绝旧基线包。宿主安装器保留原 Plugins，不自动替换已装插件；全新分发目录可直接附带匹配版本。当前升级产物见[开发入口](DEVELOPMENT.md#avalonia-1216-upgrade)。

根清单文件名固定为 `plugin.json`，区分大小写。推荐 UTF-8，可带 BOM，兼容带 BOM 的 UTF-16 和 UTF-32。按解压后的原始字节数计，含 BOM 在内最多 128 KiB。字段名不区分大小写，不能重复声明 `id` 与 `ID`。工具标识等字典键保留大小写，`RG` 与 `rg` 可以分别声明。

`apiVersion` 和 `uiApiVersion` 使用规范的 `主版本.次版本`，按整数比较两个分量，例如 `1.10` 高于 `1.9`。[打包脚本](../scripts/Read-PluginManifest.ps1) 预检协议与依赖能力、目标平台、依赖 ID 和规范三段版本。同一依赖不能重复声明同一 RID。收集许可后对[实际 ZIP](../scripts/README.md#插件打包的现有适用范围)检查入口 DLL、共享程序集和包大小等限制。安装和装载仍由[宿主兼容检查](../TractorTool.Core/Plugins/PluginManifest.cs)裁定。

管理页已提供本地 ZIP 安装/更新、启用/禁用、卸载与可用时回退，重启生效。活动版本由安装目录的管理记录明确指定；未纳入管理的多个同 ID 候选仍报告冲突，不自动选最高版本。旧 `disabledPlugins` 只用于未管理插件，接管后的状态以管理记录为准。禁用、不兼容、损坏的插件只显示清单状态，不为了获取名称而执行入口。

“清理历史版本”按用户确认列表在重启时删除旧程序并解除回退引用，保留当前版本、插件数据、恢复快照和已装依赖。旧回退代码已手动删除时也可通过此入口解除遗留记录；不要自行修改 `.management`。若新旧版本共用 Python 或 Node 环境，解除回退引用后当前版本仍受保护。无引用且无占用的旧环境可在 Packages 单独清理。

## 3. 运行目录与打包

```text
<AppRoot>/Plugins/<PluginId>/<Version>/
  plugin.json
  Entry.dll
  Entry.deps.json              # 按依赖解析需要随包提供
  私有依赖、资源、许可文件

<DataRoot>/Data/Plugins/<PluginId>/   # 插件配置和持久数据
<DataRoot>/Packages/<PackageId>/<Version>/<RID>/  # 外部工具，由宿主管理
<DataRoot>/Packages/DLL/<PackageId>/<Version>/<RID>/  # 独立原生运行库，由宿主管理
```

AppRoot 是实际软件启动目录，不是源码仓库或终端当前目录。DataRoot 默认位于 %LOCALAPPDATA%/TractorTool；修改数据根目录不改变插件代码位置。软件目录不可写时明确报错，不改装到数据目录。完整目录和启动指针规则见 [架构：目录与迁移](ARCHITECTURE.md#storage)。

<a id="dependency-kinds"></a>

### 依赖分类

| 类型 | 谁声明/提供 | 交付与使用方式 |
| --- | --- | --- |
| .NET 平台程序集 | 目标框架及宿主运行时 | 不随插件重复打包；范围来自 SDK 平台清单，不向加载器逐个补 DLL 名称 |
| 共享 SDK | Contracts、UI 及目标宿主提供的 Avalonia、FluentAvalonia、MicroCom.Runtime 共享程序集 | 引用目标 SDK 中的兼容版本；加载器核对共享身份，插件 ZIP 排除这些 DLL |
| 私有托管/原生库 | 插件自身的项目或 NuGet 依赖 | 随插件携带 DLL、必要的 deps.json、平台原生库、资源与许可；不得依赖开发机缓存或包外链接 |
| 外部可执行工具 | 插件清单声明固定版本及下载资料，用户配置可用来源，宿主负责安装与租约 | 位于 DataRoot/Packages；通过包服务取得路径，不混入插件 ZIP、不搜索 PATH、不自建下载器 |
| 独立原生运行库 | API 1.8 支持 GitHub 单 ZIP，API 1.11 支持上游归档组合；均声明 DLL 入口，宿主校验全部文件 | 位于 DataRoot/Packages/DLL；插件申请租约、在加载前登记进程期保护，再自行加载和验证 ABI |
| Python 环境 | API 1.9 的 `pythonEnvironments` 声明项目/锁摘要、Python 版本及来源 | 位于 DataRoot/Packages/uv；插件携带业务代码和锁定输入，通过环境租约运行，不随 ZIP 携带已装解释器或 venv |
| Node 环境 | API 1.10 的 `nodeEnvironments` 声明项目/锁摘要、Node 版本及来源 | 位于 DataRoot/Packages/Node；插件携带已构建业务入口，通过环境租约调用，不携带 node_modules 或全局工具链 |

`dependencies` 声明外部工具或独立原生运行库，空数组不代表插件没有私有 DLL。工具包仍可附带其所需 DLL；独立运行库使用单独的包类型，不把 DLL 当可执行工具探测。Packages 不负责托管 NuGet 库的加载；这些私有库仍随插件交付。边界见[包管理](ARCHITECTURE.md#41-包管理)。

声明和真实夹具见[DLL 接入](#native-library-packages)、[Python 接入](#python-environments)及[Node 接入](#node-environments)；运行验收只以[开发台账](DEVELOPMENT.md#dependency-extension-plan)为准。

NuGet 是构建期依赖渠道；GitHub Release、PyPI、npm 和 HTTPS 目录是外部依赖获取渠道。运行方式由声明类型决定：包服务安装工具/DLL，uv 准备 Python 环境，pnpm 准备 Node 环境；PyPI 上的原生归档不因此要求 Python 环境。包来自 NuGet 不代表它属于共享 SDK；即使宿主也使用同名私有库，插件仍须随包交付。第三方 DLL 命名为 System.* / Microsoft.* 不会获得框架兜底。具体解析顺序见[装载隔离](ARCHITECTURE.md#23-装载顺序与版本隔离)，构建模式见[第 6 节](#6-开发构建与安装验证)。

例如，插件可直接引用目标宿主随附的 `Avalonia.Controls.ColorPicker`。若插件另用宿主 SDK 未提供的 `Avalonia.*` 扩展，使用 1.1.0 或更高版本的宿主 SDK 打包，声明 UI API 1.6，并把扩展 DLL 和私有依赖放进插件 ZIP。现有插件可继续声明其实际使用的旧 UI API。

插件代码是可信的进程内代码；AssemblyLoadContext 不是安全沙箱。不承诺热卸载、不可信代码隔离或任意插件故障都不影响宿主。

ZIP 必须直接以 `plugin.json` 为根，不再套一层插件目录。当前限制：压缩包和展开总量各不超过 256 MiB、最多 5000 项、相对名称不超过 240 字符/32 层、清单不超过 128 KiB。禁止路径越界、链接/重解析点、大小写重名、Windows 保留名、ADS、尾部点/空格及共享 SDK DLL 副本。入口须为托管程序集，不能引用宿主或 Core；类型和实际私有依赖在真实加载时继续校验。

安装后版本不可原位覆盖；更新包保持完全一致的稳定 ID（含大小写），版本号提高。新版本可能读写数据格式时，必须提供自身 schema 校验/迁移；宿主会在重启更新前备份插件数据，回退时恢复。卸载默认保留数据，不能把代码目录当数据目录。待处理变更与原数据根绑定，变更完成前不要切换 profile 或手动修改管理状态。恢复流程见 [架构](ARCHITECTURE.md#24-安装更新禁用和卸载)。

## 4. 初始化、页面与生命周期

1. 入口实现 `IPlugin.InitializeAsync(PluginContext, CancellationToken)`、`StopAsync`、`DisposeAsync`。构造函数和注册函数保持轻量，I/O 与等待采用异步方式，不同步卡住 UI 线程。 宿主可同时等待多个插件初始化，不能假定其他插件已经就绪或依赖它们的启动顺序。
2. 实现 `IPluginUiModule.RegisterPages`，调用 `AddNavigationPage` / `AddSettingsPage` 注册稳定页面 ID、标题和工厂；可通过 `PluginPageOptions` 提供图标和说明。具体调用形状见 [示例入口](../tests/IndependentPlugin/ProbePlugin.cs)。
3. 宿主先初始化再暂存页面注册，并注册可选托盘菜单，整次成功后提交；注册失败不会留下半份导航或菜单。仅在注册回调期间添加页面及菜单，返回后不再修改。已就绪入口可以先打开，最终按发现顺序排列。页面工厂返回未挂到其他父控件的新页面，并设置自己的 DataContext。
4. 页面离开使用 `IPluginPageLifetime.OnNavigatedFrom` 解除订阅、释放显示资源。页面、有限任务、常驻服务分别拥有生命周期；不得在离页/隐藏窗口时取消后台业务。
5. 可选常驻活动实现 `IPluginBackgroundService.RunAsync`，响应停止令牌。清理必须兼容初始化部分失败和退出竞争，不能留下未观察的后台异常。
6. 停止并等待插件拥有的工作结束后再释放资源。宿主有有界退出等待，不能把它当作安全强杀线程或保证磁盘写入成功的机制；同步卡死的可信插件仍可能影响进程。

有限任务遵循相同所有权规则，具体业务的并发和失败策略写在各插件文档；不把业务队列参数塞进通用协议。

<a id="tray-menu"></a>

### 托盘快捷操作（UI API 1.5）

入口类额外实现 [IPluginTrayModule](../TractorTool.UI/PluginTray.cs)，清单声明 `uiApiVersion: "1.5"`。宿主在初始化后调用一次 `RegisterTrayMenu`；页面注册接口无需改动。以下方法放在插件入口类中即可演示开关：

```csharp
public void RegisterTrayMenu(IPluginTrayMenu menu)
{
    var enabled = true;
    IPluginTrayItem item = null!;
    item = menu.Add("enabled", new("启用功能", IsChecked: enabled), token =>
    {
        token.ThrowIfCancellationRequested();
        enabled = !enabled; // 实际插件先完成业务操作，再更新菜单。
        item.Update(new("启用功能", IsChecked: enabled));
        return Task.CompletedTask;
    });
}
```

- 宿主按插件名自动分组，不暴露原生菜单对象；ID 在本插件内唯一，通过现有路径标识校验。添加只允许发生在注册回调中；文字不得为空，`IsChecked=null` 为普通命令，bool 值为勾选项。
- `Update` 可从后台线程调用；停止后忽略迟到更新。文字/启用/勾选由插件显式更新，不依靠轮询；点击不会替插件修改业务状态。
- 动作在 UI 线程开始，执行期间禁用该项、防止重复点击。I/O 使用异步 API，CPU 工作自行放到后台；不要同步等待或 `async void`，返回的 Task 必须覆盖本次动作。需要进度与取消的有限任务复用 `context.Tasks`，不把长期工作藏在未观察的 Task 中。
- 菜单与插件实例同寿命，切页/隐藏窗口不清理。停止时请求取消、移除菜单，等动作结束后释放插件；失败统一写日志，其他插件仍可操作。宿主有界退出不能强杀不合作的同步代码。

独立示例见 [ProbePlugin](../tests/IndependentPlugin/ProbePlugin.cs)：右键托盘 → “独立测试插件” → 菜单计数/允许计数。测试切页与隐藏后状态保留、取消勾选后计数项禁用、显式退出、禁用插件重启后菜单消失；原有显示/退出入口继续正常。示例是机制夹具，不附带悬浮球业务；当前构建产物及运行证据只见 [开发台账](DEVELOPMENT.md#local-artifacts)。

示例常驻服务仅等待停止令牌，无定时器或心跳日志；生命周期启停由宿主统一记录，托盘计数仅在点击时变化。不要为了证明后台仍运行而在日常日志中持续输出 tick。

### 有限任务（API 1.6）

使用 `context.Tasks` 的 [任务契约](../TractorTool.Contracts/Tasks/BackgroundTasks.cs)。QueueAsync 提交单项，QueueBatchAsync 先持久化整批摘要再返回句柄；执行顺序和并发策略由插件决定，通用服务不要求所有插件串行。任务申请只包含批次标识和名称，具体参数快照及结果校验由插件拥有。

RunAsync 在后台线程调用业务回调，回调通过 IProgress 报告百分比和状态，使用提供的令牌响应取消；UI 状态自行经调度投递。回调只能在输出校验、最终提交和所属资源清理结束后正常返回实际结果。正常返回记成功并保留结果；提交后的迟到取消不把结果改成已取消。清理失败须抛出实际错误，不伪装成取消。

页面切换和隐藏不释放任务句柄或包租约；插件停止时响应生命周期取消并等待工作。宿主“日志 → 任务进度”汇总所有接入插件的任务，提供查询、单项/整批取消及“打开＋插件名”入口，按 PluginId 打开该插件第一个普通页面；没有可用页面则进入插件管理，插件无需自建任务中心。活跃任务的显式退出先确认，系统退出跳过确认并有界停止。任务摘要仅保存通用状态和结果，重启将未完成项记为中断，插件引导用户重新提交，不自动恢复执行或删除遗留用户输出。损坏摘要文件保留并阻止新执行，任务页可重试记录保存。原 PluginContext 构造/解构及旧程序集身份保留，手工测试上下文仍可能没有 Tasks，使用新能力的插件需声明 API 1.6。

### 工具进程（API 1.1）

通过 `context.Processes` 调用 [RunAsync](../TractorTool.Contracts/Processes/IProcessRunner.cs)，只传绝对工具路径和逐项参数，不拼 shell 字符串、不引用 Core 或宿主平台类。上下文保留原构造函数，因此手工测试上下文可能没有此服务；正式新宿主注入实例，非 Windows 调用明确不支持。服务不是可信沙箱，插件仍须校验业务输入和工具来源。

执行等待与页面无关，传入业务取消令牌；宿主退出/插件加载失败时服务封闭新调用并取消已有调用。根进程结束时其后代也会结束，不得用此接口启动应独立常驻的软件。返回非零退出码时由插件展示业务失败；调用取消为 OperationCanceledException，执行超时为 TimeoutException，清理失败为 IOException，不能把清理异常显示成“已安全取消”。

输出为 UTF-8，stdout/stderr 各自有长度上限和截断标记；超限仍排空管道。解析结构化输出前检查截断，必要时显式增大上限。API 1.5 的可选 `ProcessRequest.StandardOutputReceived` 顺序通知数据块，不保证完整行，超过最终捕获上限也继续通知；插件自行有界组行、解析和投递 UI。回调须快速返回、不同步等待 UI，抛异常会终止本次进程；结束标记不等于结果已校验。平台与清理边界见[进程服务](ARCHITECTURE.md#42-进程服务)。

### 外部工具接入（API 1.4）

插件在用户使用功能时调用 `TryRequestAsync`，由宿主复用已有包，或解析可信源并确认下载、安装。用户选择“先不安装”正常返回 `null`，插件保留输入并结束本次操作，不作为异常；调用方 token 取消仍抛出 `OperationCanceledException`，未提供的版本/平台抛出 `NotSupportedException`。旧 API 1.3 `RequestAsync` 的签名与拒绝时抛取消异常的语义保持兼容，新插件使用 1.4。失败应在功能页显示可处理状态。插件不自建下载器。安装包独立于插件保留，宿主设置统一清理未引用包。

清单声明固定包身份及 GitHub 安装资料，详见下节。插件初始化不自动下载、不执行安装脚本、不持有无业务需要的长期租约。GitHub 接入扩展的是 JSON 字段，未改变 PackageReference/Contracts ABI；仅 API 1.4 声明不能证明旧宿主具备此解析能力，应使用[当前宿主构建](DEVELOPMENT.md#local-artifacts)。

工具和 DLL 的下载资料须由当前版本声明。待激活和可回退版本可保护已有依赖免于清理，但不会为当前版本补充下载或修复地址。旧工具仅有 `id/version` 时，宿主可以依据匹配的回退清单核对旧收据与已安装文件。

通过 `context.Packages` 查询 [PackageStatus](../TractorTool.Contracts/Packages/IExternalPackageService.cs)，在实际使用工具时取得租约。下例与后文清单使用同一个机制夹具：

```csharp
var packages = context.Packages ?? throw new NotSupportedException("需要支持 API 1.4 的宿主。");
using var lease = await packages.TryRequestAsync(new("ripgrep", "14.1.1"), cancellationToken);
if (lease is null) return; // 用户暂不安装；保留已选择的输入，允许稍后重试。
var result = await context.Processes!.RunAsync(
    new(lease.Tools["rg"], ["--version"]),
    cancellationToken);
// 检查退出码、截断状态与版本输出；退出 using 后才释放该版本占用。
```

不能缓存租约外的工具路径再启动进程，不能在进程/输出读取仍活跃时释放租约。页面切换不应释放后台任务拥有的租约。宿主按插件生命周期收回遗漏租约，但这不替代正确的 using/取消逻辑。并发申请合并确认与安装；取消自己的等待不取消其他插件的下载。原 `AcquireAsync` 保持只获取已安装包的语义。禁用插件仍保留依赖引用，卸载重启后才解除，包文件不会联动删除。存储/事务边界见 [包管理](ARCHITECTURE.md#41-包管理)。

<a id="package-source-maintenance"></a>

### GitHub 依赖声明与验证

无需建设 TractorTool 包源。插件作者在 `dependencies[].downloads` 指明上游仓库及精确 Release 附件；用户的默认 GitHub 来源即可解析。版本和附件内容固定，变更归档或工具契约应发布新包版本，不能以相同 id/version 覆盖；不同发行方的同名工具使用独立 ID。

省略 `kind` 等同于 `"tool"`，保持旧清单、工具目录和 schema 1/2 安装记录兼容。工具使用 `tools`，原生运行库使用 `kind: "nativeLibrary"` 与 `libraries`；同一包 ID/version 不得跨插件或跨 RID 混用两类身份。

下面示例直接来自 [独立测试插件清单](../tests/PackageProbePlugin/plugin.json)：

```json
{
  "id": "ripgrep",
  "version": "14.1.1",
  "downloads": [{
    "rid": "win-x64",
    "repository": "BurntSushi/ripgrep",
    "tag": "14.1.1",
    "asset": "ripgrep-14.1.1-x86_64-pc-windows-msvc.zip",
    "sha256": "d0f534024c42afd6cb4d38907c25cd2b249b79bbe6cc1dbee8e3e37c2b6e25a1",
    "name": "ripgrep",
    "description": "命令行搜索工具，此测试只读取版本。",
    "license": "MIT OR Unlicense",
    "tools": {
      "rg": {
        "path": "ripgrep-14.1.1-x86_64-pc-windows-msvc/rg.exe",
        "versionPrefix": "ripgrep 14.1.1",
        "arguments": ["--version"]
      }
    }
  }]
}
```

`source` 可省略，默认 `https://api.github.com/`。Enterprise 声明 `https://主机/api/v3/`，用户先在“设置 → 软件设置 → 外部依赖 → 依赖来源”添加相同地址。GitHub 当前仅公开 Release、ZIP、固定 SHA256；不把 tag 自动生成的 Source code ZIP 当成编译后的工具，也不自动猜附件、latest 或版本区间。[Python](#python-environments) 和 [Node](#node-environments) 使用独立的环境声明，不能把 PyPI/npm 地址填到 GitHub `downloads.source`。

工具 `arguments` 默认 `["-version"]`，`output` 默认 stdout，可选 stderr；版本前缀归一 CRLF/LF 后比较。参数最多 16 项、每项 1024 字符、禁止 NUL；前缀最多 512 字符，包定义最多 48 KiB，最多 16 个不重复 RID。限制以 [PackageDownload](../TractorTool.Core/Packages/PackageDownload.cs)、[PackageDefinitions](../TractorTool.Core/Packages/PackageDefinitions.cs) 和 [ManifestValidator](../TractorTool.Core/Plugins/PluginManifest.cs) 为准。SHA256 核对内容，不代替对插件发布者和上游的信任。

[PackageProbePlugin](../tests/PackageProbePlugin/ProbePlugin.cs) 演示上述声明与调用，只读取版本、不搜索文件、不进入正式分发。GitHub 接口依据 [Release by tag](https://docs.github.com/en/rest/releases/releases#get-a-release-by-tag-name)，测试附件见 [ripgrep Release](https://github.com/BurntSushi/ripgrep/releases/tag/14.1.1)。

运行验收仍由用户安排，使用新宿主和隔离 profile，不需搭建虚拟源：

1. 发布宿主后用第 6 节 Build-Plugin 为测试插件打包，安装并显式退出、重新启动。
2. 点击测试插件“申请依赖并读取版本”，首次拒绝应正常返回，再次接受才下载真实 GitHub ZIP；正确版本后释放租约。
3. Packages 仅列已安装包，显示来源、版本、许可、大小与引用；已装重复申请/重启离线复用不查询 GitHub。修复期间继续显示进度、取消或错误。
4. 验证来源增删持久化、坏地址/重复的就地提示和 Warning、真实保存失败的 Error、未配置来源提示、API 404/限流/超时及坏 hash/附件拒绝。多来源不自动回退，移除来源不删包，卸载插件重启后保留包，无引用/租约才允许清理。
5. 单调用方取消不影响其他申请；退出取消查询/下载并等待清理。运行结果登记到 [A07](DEVELOPMENT.md#acceptance)，编译、网络资料核对不算通过。

<a id="native-library-packages"></a>

### 独立原生 DLL 运行库（API 1.8）

此能力纳入宿主 2.0.0，专项运行验收见开发台账。插件清单声明 `apiVersion: "1.8"`，依赖片段如下，内容来自 [SDL 真实夹具](../tests/NativeLibraryProbePlugin/plugin.json)：

```json
{
  "id": "SDL3",
  "version": "3.2.8",
  "downloads": [{
    "kind": "nativeLibrary",
    "rid": "win-x64",
    "repository": "libsdl-org/SDL",
    "tag": "release-3.2.8",
    "asset": "SDL3-3.2.8-win32-x64.zip",
    "sha256": "1a3faf0956a7b98115d79e5b5692c3b2e4bd3b19024e34d76e2e4221c1bcd70d",
    "name": "SDL 3",
    "description": "仅用于读取版本，验证原生 DLL 运行库安装和使用。",
    "license": "Zlib",
    "libraries": { "SDL3": "SDL3.dll" }
  }]
}
```

`libraries` 将逻辑入口名映射到 ZIP 内相对 `.dll` 路径，要求 1–32 项；不能同时声明工具，`tools` 可省略或为空。当前接受 `win-x64`、`win-x86`、`win-arm64`，宿主使用当前 RID；每个声明入口必须是匹配架构的非 CLR PE DLL。纯托管程序集不是这类包。包内应包含完整传递运行库、资源和许可；上游提供多份 ZIP/wheel 时，可使用下方 API 1.11 的静态归档映射；插件负责选择完整文件集合，宿主只执行通用校验和安装。

宿主安装时不加载 DLL：校验归档、静态检查入口，保存全部载荷文件的长度和 SHA256；每次申请租约复验完整文件集合，包含辅助 DLL 与资源。新增、缺失或损坏文件会使申请失败，可在未占用时修复。安装生成的根 `receipt.json` 和 `.package-files.json` 是保留元数据，不能由归档提供。ABI、初始化、设备或编解码能力仍由插件验证，安装成功不代表这些业务能力通过。

最小申请流程如下；[`SdlVersionProbe.Read`](../tests/NativeLibraryProbePlugin/SdlVersionProbe.cs) 是夹具的插件侧加载器，按绝对路径加载并缓存句柄、读取版本，不是宿主 API：

```csharp
var packages = context.Packages ?? throw new NotSupportedException("需要 API 1.8 宿主。");
using var lease = await packages.TryRequestAsync(new("SDL3", "3.2.8"), cancellationToken);
if (lease is null) return;
cancellationToken.ThrowIfCancellationRequested();
lease.RetainUntilProcessExit(); // 必须早于 NativeLibrary.Load、P/Invoke 等首次加载尝试。
var version = SdlVersionProbe.Read(lease.Libraries["SDL3"]);
if (version != 3_002_008) throw new InvalidDataException("SDL 运行库版本不符。");
// using 只释放普通租约；无论加载成功或部分失败，进程期保护仍保留。
```

`Libraries` 返回已校验入口的绝对路径，`Directory` 可定位同包资源；禁止自行拼接数据根、修改全局 `PATH` 或更改已安装文件。插件负责传递 DLL 的受限搜索路径和句柄生命周期；夹具使用 DLL 自身目录及 System32，不搜索工作目录。进程期保护不能撤销，普通租约、页面关闭、插件停止或服务 Dispose 均不解除；退出后才能修复，清理还须没有持久引用。即使插件认为已释放全部句柄，也不据此开放热替换；本机制不保证同名 DLL 的进程内隔离。

夹具通过 Windows `LoadLibraryExW` 限定搜索范围。不要将外部包路径直接交给带 `Assembly` 参数的 `NativeLibrary.Load`：该重载先调用插件 ALC，而现有 ALC 的私有库解析边界仍限于插件代码目录。外部运行库接入不放宽这一边界。

真实申请、版本调用、拒绝重试、占用显示、重启清理和损坏修复方法见[夹具 README](../tests/NativeLibraryProbePlugin/README.md)。该项目不进入正式插件自动发现范围；构建和静态审查不代表 Windows 原生加载已验收，结果归 [A30](DEVELOPMENT.md#acceptance)。

<a id="native-archive-packages"></a>

### 原生归档组合（API 1.11）

沿用 `dependencies[].downloads`、`kind: "nativeLibrary"`、`rid/name/description/license/libraries` 与原租约调用。选择此方式时，省略 GitHub 的 `repository/tag/asset/sha256`；完整真实声明见 [AB 审片清单](../Plugins/TractorTool.Plugins.MediaCompare/plugin.json)。旧工具、GitHub 单 ZIP 和已装 schema 1/2/3 不必改写。

| 字段 | 规则 |
| --- | --- |
| `sourceKind` / `source` | `pythonIndex` 配置 HTTPS Simple 索引；默认 `https://pypi.org/simple/` 已内置。`https` 配置公开 HTTPS 文件目录，用户须先添加同一来源 |
| `archives` | 1–16 份固定 ZIP 或 `.whl`；每份 `url`、64 位 `sha256` 和非空 `files`。只把 wheel 当归档，不创建 Python 环境或执行安装代码 |
| `files` | 精确归档内文件名到安装相对路径的字典，均使用正斜杠；没有通配符、脚本或自动依赖推导。每个安装目标在全部归档中只能声明一次，重复 DLL 由插件作者选定一份 |
| 来源约束 | 默认 PyPI 的文件必须在 `files.pythonhosted.org`；自定义索引限同源；HTTPS 文件目录限同源及目录前缀。URL 禁止认证、查询串、片段和非默认端口，最终重定向仍检查 |
| 大小与路径 | 全部归档累计下载最多 256 MiB、展开 1 GiB、条目 10000；完整定义最多 48 KiB。未选条目仍检查链接、路径、类型、重名和限额。禁止映射到 `receipt.json`、`.package-files.json` 或其下级路径 |

组合身份包括来源、每份地址/摘要及文件映射；变更这些内容或入口契约须使用新包版本或独立 ID。schema 4 收据保留完整配方，离线复用不依赖插件目录；修复可从收据准备，但来源必须仍在配置中。全部输入校验、映射与原生入口验证完成后才一次提交，失败不发布半成品。加载前仍必须调用 `RetainUntilProcessExit()`。

归档内许可可按映射安装；额外许可原文、NOTICE 及组件对应也可作为插件静态文件随包交付。插件作者负责文件选择与许可完整性，不能假定一个 wheel 包含所有第三方许可。框架不执行补许可安装器或推导媒体模块。

<a id="dependency-extension-contract"></a>

### Python 与 Node 的跨版本复用

同一插件的同一语言环境应沿用稳定的环境 ID。项目与锁文件原始字节、来源、运行时、平台和工具链一致时，宿主可跨版本复用已校验环境。仅升级插件时无需联动修改依赖项目的版本字段，换行变化也会改变安装输入。插件版本不同仍分别登记引用。不同插件、不同语言或不同环境 ID 之间保持隔离。

<a id="python-environments"></a>

### Python 环境（API 1.9）

此能力纳入宿主 2.0.0。首轮仅支持 `win-x64`、CPython **3.13.18**，宿主固定 uv **0.13.10** 与 Python 上游构建 **20261124**；插件无需安装系统 Python，也不能自行换工具链。旧工具、原生包及 API 1.0–1.8 保持原调用；新插件声明 `apiVersion: "1.9"`，在根清单增加 `pythonEnvironments`。实际示例见[测试清单](../tests/PythonEnvironmentProbePlugin/plugin.json)。

| 环境字段 | 规则 |
| --- | --- |
| `id` | 插件内唯一的环境名，用于 `TryRequestPythonAsync`，例如 `worker` |
| `pythonVersion` | 当前为 `3.13.18`，不接受版本范围 |
| `project` / `lock` | 插件包内相对路径，须为同目录的 `pyproject.toml` / `uv.lock`；默认 `Python/pyproject.toml` / `Python/uv.lock` |
| `projectSha256` / `lockSha256` | 随包原始字节的 SHA256；更新内容或换行后重新计算，建议固定 LF |
| `source` | 默认 `https://pypi.org/simple/`；自定义 HTTPS Simple 索引须已在宿主添加，不能带认证、查询参数或非标准端口 |
| `description` | 首次安装确认中的用途说明，最长 1000 字符 |

交付专门用于环境准备的精简项目：`[project]` 可含 name、version、requires-python、dependencies、description，`[tool.uv]` 只允许 `package = false`；不带 build-system、workspace、额外索引、依赖组或其他工具配置。由固定 uv 生成 `uv.lock`，宿主核对项目/锁一致后冻结同步，只安装普通索引 wheel，不安装项目本身，不接受 editable、本地目录、VCS、直接 URL、源码构建或依赖启动钩子。锁中每个非根包须来自所声明的单一索引并有 wheel/SHA256；默认 PyPI 允许 files.pythonhosted.org，自定义索引附件须同主机。不为适配现有复杂项目放宽安装策略。

```csharp
var packages = context.Packages ?? throw new NotSupportedException("需要 API 1.9 宿主。");
using var environment = await packages.TryRequestPythonAsync("worker", cancellationToken);
if (environment is null) return; // 用户拒绝，之后仍可重试。
var result = await environment.RunAsync(new ProcessRequest(environment.PythonPath,
    ["-c", "import idna; print(idna.__version__)"])
    { Timeout = TimeSpan.FromSeconds(30) }, cancellationToken);
```

`IPythonEnvironmentLease.RunAsync` 只接受自身 `PythonPath`，占用持续到插件作用域的进程树清理和输出排空完成；不要改用全局进程服务绕过该占用。宿主强制 `-I -B -X utf8` 隔离运行、统一输出编码并清除 Python/uv 继承配置，因此当前目录、业务脚本目录和 `PYTHONPATH` 不会自动加入模块搜索路径。执行随插件交付的脚本时使用绝对路径；如需导入同目录业务模块，由脚本明确设置自身代码搜索路径。第三方包从受管 venv 导入，不向环境写 pyc、业务输出或新包。

目录通过租约获取，不硬编码布局或跨启动保存绝对路径。宿主保留原项目/锁快照，插件卸载后仍可按原资料维护；迁移会在新根重建，不能直接搬 venv。业务数据使用既有插件数据接口；wheel 中的 DLL 留在 Python 环境，不抽入独立 DLL 分类。来源移除不删除已装环境，重建时须重新满足来源策略。归属、引用、修复和迁移规则见[扩展数据管理](ARCHITECTURE.md#dependency-extension-storage)。

真实 PyPI 夹具使用 `idna==3.11`，输入、调用及用户验收方法见 [PythonEnvironmentProbePlugin](../tests/PythonEnvironmentProbePlugin/README.md)；构建成功不代表环境安装、离线复用或迁移已通过。

<a id="node-environments"></a>

### Node 环境（API 1.10）

此能力纳入宿主 2.0.0。首轮仅支持 `win-x64`、Node.js **24.22.3**，宿主固定 pnpm **10.34.9**。插件声明 `apiVersion: "1.10"`，在根清单增加 `nodeEnvironments`，最多 8 项，ID 在插件内不重复。普通旧插件无需改清单或重新编译。

| 字段 | 要求 |
| --- | --- |
| `id` / `description` | 插件内环境名及用途，用于 `TryRequestNodeAsync` 与安装确认 |
| `nodeVersion` | 当前固定为 `24.22.3` |
| `project` / `lock` | 包内同目录 `package.json` / `pnpm-lock.yaml`；默认 `Node/package.json` / `Node/pnpm-lock.yaml` |
| `projectSha256` / `lockSha256` | 原文件字节的 SHA256；各不超过 2 MiB，构建时不得改换行后继续使用旧摘要 |
| `source` | 默认 `https://registry.npmjs.org/`；其他无认证 HTTPS npm registry 先在来源页登记 |

`package.json` 只接受普通单项目的名称、版本、private、type、description、license、固定 `packageManager: "pnpm@10.34.9"`、engines、dependencies 和 optionalDependencies；不需要的可选字段省略。依赖使用普通 semver 约束，锁文件必须为 pnpm 10 的 `lockfileVersion: '9.0'`、唯一 `.` importer，每个 registry 包附 SHA512 或 SHA256 完整性摘要。禁用开发依赖、workspace、本地/Git/直接 URL、alias、patch、catalog、脚本及配置钩子；首轮不接受显式 tarball 来源。宿主先校验原始 YAML，再由固定 Node 随附的 node-semver 验证版本约束，最后以 frozen 模式安装；项目与锁不一致直接失败，不自动解锁或修改输入。

Node/pnpm 下载使用宿主固定摘要；安装配置由宿主生成，不读取插件 `.npmrc`、`.pnpmfile.cjs` 或用户 pnpm 配置。`hoisted + copy` 使已装环境不依赖下载缓存，安装后环境内仍拒绝链接并记录完整文件集合。pnpm 的缓存项目登记由宿主管理，不属于插件可声明的链接。依赖的安装脚本不会执行；需要 node-gyp、下载型 postinstall 或现场构建的包不在首轮支持范围，插件应提供已有可直接运行的依赖。

```csharp
using var environment = await context.Packages!.TryRequestNodeAsync("worker", cancellationToken);
if (environment is null) return; // 用户拒绝
var result = await environment.RunAsync(new ProcessRequest(environment.NodePath,
    ["--input-type=commonjs", "-e", script, Path.Combine(environment.Directory, "package.json")]), cancellationToken);
```

`INodeEnvironmentLease.RunAsync` 只运行自身 `NodePath`，强制 `--no-global-search-paths`，清除 NODE/npm/pnpm 配置变量，并保护环境直到进程树与输出排空。不要把路径脱离租约交给全局进程调用。`Directory` 是环境项目目录；外部业务脚本不会仅因工作目录改变就从这里导入包。CJS 入口显式用 `require('node:module').createRequire(环境 package.json 绝对路径)` 导入依赖；ESM 可用 `createRequire` 或由它解析后动态导入，不依赖 `NODE_PATH`。业务代码、输出和数据仍归插件，不能写入受管环境。

身份、修复和迁移与 Python 遵循同一生命周期；迁移在目标最终路径按保留输入重建，缓存独立清理。单一 registry 是输入/配置策略，不是对可信插件或 HTTP 重定向的网络沙箱。真实 npm 夹具、操作入口及预期输出见 [NodeEnvironmentProbePlugin](../tests/NodeEnvironmentProbePlugin/README.md)。

## 5. 统一 UI 与设置

- 页面采用 Avalonia/MVVM，复用宿主 UI SDK 的 `SettingRow`、`ToolIcon` 和 [共享样式](../TractorTool.UI/Styles/SharedStyles.axaml)；业务布局放插件自己的 View。
- 样式归属遵循 [公共 UI / 宿主 / 页面边界](ARCHITECTURE.md#ui-style-ownership)。页面可以有局部 `Styles` 调整列表密度等布局，不向 Application 注入全局规则，不引用 `TractorTool/Styles/ShellStyles.axaml` 或依赖 `shell`、`rail`、`PagePresenter` 等宿主私有标识。
- 颜色使用主题动态资源，支持深色、浅色、跟随系统和主题色，不再安装第二套全局主题。工具身份可用彩色图片并保留原色；设置和工具栏操作使用共享单色符号，随主题调整前景色。
- 切页由宿主 PageHost 统一呈现和过渡，页面不得绕过导航所有权控制宿主窗口。UI API 1.4 可在页面上 `AddHandler(PageHost.NavigatingFromEvent, (_, e) => e.Cancel = ...)` 取消离页；嵌套设置页由设置容器转发。PageHost 已移除内部 FAFrame，不再触发其 NavigatingFrom/NavigatedFrom/NavigatedTo 事件；依赖这些实现细节的页面须迁移，初始化使用 Loaded，清理仍使用 IPluginPageLifetime（必要时幂等处理 Unloaded）。仅使用已有 Present/Clear 的插件不必因此改版或重新编译。
- 普通控件直接使用当前 FluentAvalonia 主题；共享 MotionStyles 自动将“界面动画”偏好应用到控件及模板子元素，不为每个开关另写动画、定时器或复制模板。公共表面复用 card / themeSurface / SettingRow 等样式，主题过渡时长只有 UI SDK 一个来源；不要依赖已移除的主窗口 themeTransitions class。
- 自定义 Animation/Composition 读取已有共享库的 `FluentAvalonia.Core.FAUISettings.AreAnimationsEnabled()`，自行取消其拥有的动效；普通属性 Transitions 和 PageHost 已由公共层处理。Motion.Configure 是宿主组装入口，插件不调用它或覆盖 AppMotionEnabled 全局偏好；不通过关闭全局时钟影响进度指示。第三方已开始的展开过渡可能短时继续，详见 [统一 UI](ARCHITECTURE.md#ui)。
- 有交互状态的列表使用稳定模型与可观察集合原位更新，避免每次刷新 Clear/替换整份 ItemsSource，造成动画中断、选择或焦点丢失；失败回退要覆盖“模型值未变、控件已操作”的分支。
- 后台变化经 UI 调度更新状态；列表、日志和订阅须有边界。加载、空、失败状态明确，长路径与较窄窗口可用。
- 保持绑定类型正确。字符串是否为空使用显式布尔属性并通知变化，不用 `!!字符串` 强制转换；不能用关闭编译绑定掩盖路径错误。
- 配置模型实现 `IVersionedSettings`，通过 `context.Settings.Load<T>(name)` / `Save<T>(name, value)` 读写；该存储已绑定插件 ID。名称变化不能导致数据换目录。
- 模型变更须兼顾已有配置、版本拒绝/迁移与回退，不在读取失败时覆盖原文件。插件专属设置由插件自己解释，宿主不理解业务字段。
- 日志通过上下文记录可定位的插件/操作信息，不输出用户正文、凭据或其他敏感数据。API 1.7 支持 `context.Log.Write(AppLogLevel.Warning, context.PluginId, message)`；原 Write 签名保留，无异常为 INFO、带异常为 ERROR。调用新重载的插件须声明 API 1.7。
- 记录重要操作结果、生命周期和失败，不记录日常导航、逐帧进度或重复刷新。正常取消记 INFO，能力降级记 WARNING，真正失败带必要异常记 ERROR；未请求的取消不能冒充用户取消。公共任务服务已记录排队/执行/取消/终态和每 10% 或阶段变化，插件无需重复写一套公共任务日志。
- 更新优先订阅事件；若确有无法避免的轮询，应在实际启用时记录一次面向开发者的优化 WARNING，说明范围、频率和退出条件，禁止每轮刷屏。宿主 Windows 进程树清理通过 Job 通知及截止时状态核对完成，不再定时轮询。

### 可选插件图标（UI API 1.2）

普通页面和设置页面均可提供图标元数据，例如：

```csharp
registry.AddNavigationPage("main", "我的工具", () => new MyToolView(),
    new PluginPageOptions(ToolIconKind.Tools, "工具说明")
    {
        IconPath = "Assets/icon.png"
    });
```

将 PNG 实际复制到 `<AppRoot>/Plugins/<PluginId>/<Version>/Assets/icon.png`，随包附素材许可。项目可用 `<None Update="Assets/**" CopyToOutputDirectory="PreserveNewest" />` 复制资源。此字段不接受 avares URI、网络地址、绝对路径、`.`/`..` 路径段或越出版本包的链接；大小不超过 2 MiB，宽高分别在 1–1024 像素之间，建议透明背景、正方形 256×256。

省略或图片无效时使用 `Icon` 指定的符号，宿主记录加载失败且仍允许打开页面。宿主负责加载、缓存和释放，页面注册时不必创建 Bitmap；不要释放从宿主共享的图片。直接给公共控件设置自行创建的 ImageSource 时，仍由创建者管理该图片的生命周期，控件只负责显示。

## 6. 开发、构建与安装验证

使用 VS Code 和现有 Avalonia/.NET 工作流，打开根 [TractorTool.slnx](../TractorTool.slnx)。正式插件在 Plugins 分组，检查和机制夹具在 tests 分组；新增插件工程也应加入解决方案，不能靠排除工程维持独立性。宿主项目仍禁止引用具体插件。

| 用途 | 引用与构建方式 |
| --- | --- |
| 日常编辑/构建 | 不传 `HostSdkDir`；插件 `ProjectReference` 公开 Contracts/UI，普通解决方案还原、构建和设计时分析使用同一依赖图；无需预先发布宿主 |
| 独立插件交付 | 显式传入有效 `HostSdkDir`；公共 SDK 改为已发布 Contracts/UI DLL，`Private=false`。打包脚本还原并重建插件，校验清单中的 Avalonia 版本与目标宿主一致，检查共享程序集副本 |
| 检查源码开发 | 检查工程默认引用被测项目；这只方便编辑和编译，不能作为独立安装证明 |
| 发布产物检查 | IntegrationChecks 显式传 `HostSdkDir`；ClipboardChecks 同时传 `HostSdkDir` 和 `PluginBuildDir`，只引用指定产物。缺少任意路径或 DLL 明确失败 |

参考 [IndependentPlugin.csproj](../tests/IndependentPlugin/IndependentPlugin.csproj) 的互斥条件。模式取决于是否显式提供产物路径，不随 Debug/Release 或 `DesignTimeBuild` 偷换。指定坏路径不会回退源码；切换模式时不要使用 `--no-restore`，条件依赖变化需要重新还原。正式脚本强制重新编译，避免沿用日常源码构建的 DLL。

共享 Avalonia 引用仅包含编译/构建资产，不能仅凭 `PrivateAssets=all` 推定输出中没有运行库；以实际产物及打包检查为准。CommunityToolkit.Mvvm 等不在共享名单中的库仍属于插件私有依赖，须随包提供和保留许可。

在 VS Code 中正常开发可直接构建解决方案：

```powershell
dotnet build TractorTool.slnx -c Debug -m:1 -nr:false
```

插件开发输出保留在该工程的 bin 下，不自动复制进调试宿主的 Plugins，不绕过安装状态覆盖现有版本。源码模式可能包含公共项目的传递依赖，不能把整个 bin 目录当正式插件包。需要安装时使用下方独立打包流程；宿主和插件版本各自维护。

仓内单插件交付可在 VS Code 运行 **TractorTool：发布单个插件**，或执行 `./scripts/Build-Plugin.ps1 -SelectPlugin`。按编号选择，直接回车取消。默认从当前源码发布纯宿主 SDK，仅编译选定插件，交付本次 `plugin/` 下的 ZIP 和 `.sha256`。指定目标宿主或仓外工程时使用下方命令。

独立交付须核对依赖与许可。自动准备 SDK 时脚本会核对构建前后的宿主文件和摘要。显式传入 `-HostSdkDir` 时由调用方核对，整包和离屏验证各自统一清点一次。源码模式编译不能代替独立构建证据，ZIP 安装、DLL 装载及真实交互也分别取证。

仓内插件引用 Avalonia、MVVM 时，`PackageReference` 沿用[框架版本](../Directory.Packages.props)。仅供插件业务使用的 NuGet 库，在插件自己的 `.csproj` 中用 `<PackageReference Include="包名" VersionOverride="版本" />` 定版。MVVM 和业务私有库随使用它们的插件交付。仓外插件自行管理 NuGet 版本，按目标宿主填写 `plugin.json` 的 `avaloniaVersion`。脚本从插件目录调用 `dotnet`，仓外项目可用自己的 `global.json` 选择 SDK。

[Build-Plugin](../scripts/Build-Plugin.ps1) 要求 PowerShell 7.4+。仓内开发与 CI 使用根 [global.json](../global.json) 锁定的 .NET SDK。脚本复制实际随包的 MVVM 许可及插件自备许可，其他私有库许可由插件作者提供，详见[脚本适用范围](../scripts/README.md#插件打包的现有适用范围)。

以下是命令示例，未表示已经执行；从仓库根目录操作，两个输出位置均使用新目录：

```powershell
# 已有兼容发布宿主时可复用其目录，省略本行。
./scripts/Publish-Host.ps1 -Output ./artifacts/manual-publish
# 同前文的依赖机制夹具；Project 可替换为适用的插件工程。
./scripts/Build-Plugin.ps1 -Project ./tests/PackageProbePlugin/PackageProbePlugin.csproj -HostSdkDir ./artifacts/manual-publish -Output ./artifacts/manual-plugin
```

将输出 ZIP 拖入“插件”页或选择“安装 / 更新”，确认后显式退出并重启；关闭到托盘不算重启。检查使用隔离发布副本与 profile，不覆盖正在使用的版本。新版本不得原位覆盖；SDK 投影等不在共享名单中的私有库及其许可仍须随插件交付。

[Verify-PluginHost](../scripts/Verify-PluginHost.ps1) 会运行核心和 Headless 集成检查，不属于普通打包步骤；[验证入口](DEVELOPMENT.md#automated-checks)区分会运行程序的检查与纯静态校验，未经新授权不自动执行。插件安装后仍须验证页面/设置注册、持久化、错误状态及生命周期；结果只登记到开发台账。

## 7. 插件交付要求

### 许可与源码

仓库 `Plugins/<工程目录>/` 是官方插件发布范围。其自有代码采用 [MPL-2.0](../LICENSE)，打包时自动附上 `TractorTool-LICENSE.txt` 和 [TractorTool-SOURCE.txt](../TractorTool-SOURCE.txt)。保留这两个根文件名供脚本使用。官方独立 ZIP 的对应源码从该附件所在 Release 获取，插件版本不能替代软件标签。另行分发开发包或修改版时，分发者须向接收者提供受 MPL 覆盖的对应源码和获取说明。

仅使用公开 SDK、没有复制受 MPL 覆盖代码的独立插件可由作者选择许可。仓外工程用 `-Project` 打包，脚本不会加上 TractorTool 的项目许可。请让工程将自身许可和声明复制到输出目录，第三方材料仍按各自条款随包提供。不要把独立授权的工程放进官方插件自动发现目录。

### 交付检查

- 提供清单、兼容 SDK/平台、入口、全部私有运行依赖与许可；在已发布宿主中验证，不能只在 IDE 内可用。
- 覆盖缺少依赖、坏 DLL、协议/平台不匹配、禁用、初始化/注册/页面失败等适用分支；错误可定位且不留下部分注册。
- 验证页面与设置注册、深浅色/主题色、重启持久化和相关生命周期；有限任务与常驻服务各自验收。
- 仅使用隔离数据和临时发布副本。静态检查、构建、自动化、集成、真实系统/UI/硬件分别报告。
- 业务特有的用例和实现范围放各插件文档；当前结果和限制写 DEVELOPMENT.md，已完成轮次的执行详情归 PROJECT_HISTORY.md。用户接手运行测试，未经新指示不自动启动验收程序。

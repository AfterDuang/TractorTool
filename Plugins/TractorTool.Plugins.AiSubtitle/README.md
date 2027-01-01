# AI 字幕

[下载模型与试用](../../Docs/Plugins/AiSubtitle.md#下载模型与试用) · [插件内部架构](../../Docs/Plugins/AiSubtitle.md#subtitle-architecture) · [开发与验收 A35](../../Docs/DEVELOPMENT.md#a35)

| 修改内容 | 入口 |
| --- | --- |
| 版本、环境声明、程序集与发布内容 | [plugin.json](plugin.json)、[工程文件](TractorTool.Plugins.AiSubtitle.csproj)、[第三方说明](NOTICE.md) |
| 页面注册、活动命令退出 | [AiSubtitlePlugin.cs](AiSubtitlePlugin.cs) |
| 制作与校对页面、文件选择、时间轴定位与导出确认 | [SubtitleView.axaml](Views/SubtitleView.axaml)、[SubtitleView.axaml.cs](Views/SubtitleView.axaml.cs) |
| 宿主插件设置与偏好 | [SubtitleSettingsView.axaml](Views/SubtitleSettingsView.axaml)、[SubtitleDefaults.cs](ViewModels/SubtitleDefaults.cs) |
| 模型卡片、位置选择与拖放 | [ModelCard.axaml](Views/ModelCard.axaml)、[ModelCard.axaml.cs](Views/ModelCard.axaml.cs)、[FileDrop.cs](Views/FileDrop.cs) |
| 媒体选择、制作字幕、待补原文定位、校对和导出 | [SubtitleViewModel.cs](ViewModels/SubtitleViewModel.cs) |
| 模型导入、保存位置、确认下载 | [ModelsViewModel.cs](ViewModels/ModelsViewModel.cs) |
| 下载与字幕各自的页面进度、取消和退出 | [ActivityView.axaml](Views/ActivityView.axaml)、[OperationViewModel.cs](ViewModels/OperationViewModel.cs) |
| 固定模型版本、许可、文件大小和 SHA256、会话内复用 | [Models.json](Models.json)、[ModelCatalog.cs](Processing/ModelCatalog.cs) |
| 保存位置预检、缺失量、下载与校验进度 | [ModelDownload.cs](Processing/ModelDownload.cs) |
| HTTPS 流式读取、断点续传、响应校验和空闲超时 | [ModelTransfer.cs](Processing/ModelTransfer.cs) |
| 环境预检、页内租约复用、宿主任务、阶段进度、耗时与任务目录清理 | [SubtitleJob.cs](Processing/SubtitleJob.cs)、[JobProgress.cs](Processing/JobProgress.cs) |
| 音轨探测、识别语种与音轨语言映射、音频提取和进程输出分行 | [Media.cs](Processing/Media.cs)、[OutputLines.cs](Processing/OutputLines.cs) |
| 推理进程及统计解析、时间轴换算和译文合并 | [Inference.cs](Processing/Inference.cs) |
| 待补标记、译文状态、草稿与 SRT 编号 | [SubtitleProject.cs](Processing/SubtitleProject.cs)、[ProjectStore.cs](Processing/ProjectStore.cs) |
| Cohere Transcribe 2.0 2B、Vulkan 设备选择、音频分段与截断重试、词时间戳与断句 | [recognize.py](Python/recognize.py)、[pyproject.toml](Python/pyproject.toml)、[uv.lock](Python/uv.lock) |
| 对白分批、分段语境、统一译名、前后文与复核条件 | [dialogue.mjs](Node/dialogue.mjs) |
| Windows 短路径联接、Vulkan 推理、约束输出、补译与统计 | [translate.mjs](Node/translate.mjs)、[package.json](Node/package.json)、[pnpm-lock.yaml](Node/pnpm-lock.yaml) |

修改运行依赖时按 [Python](../../Docs/PLUGIN_DEVELOPMENT.md#python-environments) 或 [Node](../../Docs/PLUGIN_DEVELOPMENT.md#node-environments) 规范重新锁定，更新 `plugin.json` 中对应项目与锁文件的 SHA256，保留 LF。识别和翻译各使用一个固定版本的 GGUF 文件。权重和运行环境均不进插件目录。

从仓库根目录单独构建插件包。

```powershell
./scripts/Build-Plugin.ps1 -Project ./Plugins/TractorTool.Plugins.AiSubtitle/TractorTool.Plugins.AiSubtitle.csproj
```

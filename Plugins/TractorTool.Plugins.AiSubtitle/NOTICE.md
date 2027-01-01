# AI 字幕

插件使用宿主的 Avalonia、FluentAvalonia 和 TractorTool 公开 SDK。随包提供 CommunityToolkit.Mvvm 的 MIT 许可和第三方声明，打包脚本从实际还原的 NuGet 包提取到 Licenses。

音轨探测和音频提取使用宿主按需准备的 [FFmpeg / ffprobe 9.0.2](https://github.com/GyanD/codexffmpeg/releases/tag/9.0.2)。制品及许可信息见插件清单，ZIP 不含这些工具。

图标来自 Microsoft [Fluent System Icons · Chat](https://github.com/microsoft/fluentui-system-icons/blob/883bef1e12d37343d0b2a64a1af43d0209de1128/assets/Chat/SVG/ic_fluent_chat_32_color.svg)，MIT 许可见 [Assets/LICENSE-FluentSystemIcons.txt](Assets/LICENSE-FluentSystemIcons.txt)。

Python、Node 及其依赖由宿主按用户确认和锁文件在本机准备，适用各自的许可。识别使用 [transcribe-cpp](https://pypi.org/project/transcribe-cpp/0.6.0/)、[transcribe-cpp-native](https://pypi.org/project/transcribe-cpp-native/0.6.0/) 和 [NumPy](https://numpy.org/)，翻译使用 [node-llama-cpp](https://github.com/withcatai/node-llama-cpp)。

插件包不包含模型权重。请从上游取得匹配版本并遵守其许可。

- [Cohere Labs / Cohere Transcribe 2.0 2B](https://huggingface.co/CohereLabs/cohere-transcribe-2.0) · [Handy 转换的 F16 GGUF](https://huggingface.co/handy-computer/cohere-transcribe-2.0-gguf/tree/c5ee570b152bafdede71a08da15a10526d889209) · Apache-2.0
- [IndexTeam / Index-Translate-9B-GGUF](https://huggingface.co/IndexTeam/Index-Translate-9B-GGUF) · Apache-2.0

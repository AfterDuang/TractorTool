# PS图层导入AE

先读[使用说明与验收方法](../../Docs/Plugins/PsToAe.md)。插件只引用公开 Contracts 和 UI，注册一个导航页，按需连接用户已打开的 Photoshop 与 After Effects。

| 修改内容 | 入口 |
| --- | --- |
| 清单、页面注册、退出等待 | [plugin.json](plugin.json)、[PsToAePlugin.cs](PsToAePlugin.cs) |
| 自适应布局、进度和结果区滚动 | [Views/TransferView.axaml](Views/TransferView.axaml)、[Views/TransferView.axaml.cs](Views/TransferView.axaml.cs) |
| 预览、导入提示、宿主阶段进度与页内逐层进度、取消和结果 | [ViewModels/TransferViewModel.cs](ViewModels/TransferViewModel.cs) |
| 图层树传递、批次副本释放、素材边界、命名与交付 | [Transfer/LayerTransfer.cs](Transfer/LayerTransfer.cs) |
| Windows STA、COM、按操作组装 JSX 和返回值 | [Transfer/AdobeSession.cs](Transfer/AdobeSession.cs)、[Scripts/Result.jsx](Scripts/Result.jsx) |
| PS 文档快照、图层描述符、启用的样式实例 | [Scripts/Document.jsx](Scripts/Document.jsx)、[Scripts/ActiveEffects.jsx](Scripts/ActiveEffects.jsx) |
| PS 选层、图层混合模式映射、穿透子组、剪贴链、调整作用范围与合并判断 | [Scripts/Selection.jsx](Scripts/Selection.jsx) |
| 分层副本复用、快照恢复、图层隔离与混合重置、调整蒙版、画布扩展与 PNG 裁剪 | [Scripts/Photoshop.jsx](Scripts/Photoshop.jsx) |
| 支持的调整类型、原生效果标识、可直接写入的数值参数 | [Scripts/Adjustments.jsx](Scripts/Adjustments.jsx) |
| 可编辑图层样式参数映射 | [Scripts/Styles.jsx](Scripts/Styles.jsx) |
| 渐变色标与复杂调整参数共用的临时 PSD、AE 效果转移和引用检查 | [Scripts/EffectDocument.jsx](Scripts/EffectDocument.jsx)、[Scripts/EffectLayers.jsx](Scripts/EffectLayers.jsx) |
| BridgeTalk 连接、读取和复核目标合成 | [Scripts/Bridge.jsx](Scripts/Bridge.jsx)、[Scripts/Target.jsx](Scripts/Target.jsx) |
| AE 导入、裁剪定位、折叠变换、混合模式写入与回读、调整层与样式写入、失败回滚 | [Scripts/AfterEffects.jsx](Scripts/AfterEffects.jsx) |

构建与安装见[插件规范](../../Docs/PLUGIN_DEVELOPMENT.md#6-开发构建与安装验证)。JSX 以文件名嵌入程序集，更新脚本需重新打包。资源授权见 [NOTICE](NOTICE.md)。

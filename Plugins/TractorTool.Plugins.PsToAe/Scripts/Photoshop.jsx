var exportStateName = "TractorTool Export";

// 仅在批量导出的分层副本上创建快照。普通历史步数有限，且显隐变化不一定可撤销。
function saveExportState() {
    var c = charIDToTypeID, request = new ActionDescriptor();
    var snapshot = new ActionReference(), current = new ActionReference();
    snapshot.putClass(c("SnpS"));
    request.putReference(c("null"), snapshot);
    current.putProperty(c("HstS"), c("CrnH"));
    request.putReference(c("From"), current);
    request.putString(c("Nm  "), exportStateName);
    request.putEnumerated(c("Usng"), c("HstS"), c("FllD"));
    executeAction(c("Mk  "), request, DialogModes.NO);
}

function closeCopy(copy, restore) {
    try {
        if (app.activeDocument.id != copy.id) app.activeDocument = copy;
        copy.close(SaveOptions.DONOTSAVECHANGES);
    } finally {
        if (restore && app.activeDocument.id != restore.id) app.activeDocument = restore;
    }
}

function closeExportBatch(expected, copyId, complete) {
    var source, copy;
    for (var i = 0; i < app.documents.length; i++) {
        var doc = app.documents[i];
        if (doc.id == expected.documentId) source = doc;
        else if (doc.id == copyId) copy = doc;
    }
    // 用户可能已切换或关闭文档。只关闭本批副本，不抢回其他文档的焦点。
    var active = copy && app.activeDocument.id == copyId;
    if (copy) closeCopy(copy, active ? source : app.activeDocument);
    if (complete) {
        if (!active) throw Error("Photoshop 导出副本已切换或关闭，请重新导入。");
        checkDocument(expected);
    }
    return true;
}

function exportLayer(expected, item, path, fullCanvas, batch, copyId) {
    var copy, s = stringIDToTypeID, previous = app.displayDialogs;
    var file = new File(path);
    if (file.exists) throw Error("临时 PNG 已存在，请重新导入。");

    function selectOnly(layer) {
        var ref = new ActionReference(), request = new ActionDescriptor();
        ref.putIdentifier(s("layer"), layer.id);
        request.putReference(s("null"), ref);
        request.putBoolean(s("makeVisible"), false);
        executeAction(s("select"), request, DialogModes.NO);
    }

    function disableStyles(layer, keys) {
        if (layer.allLocked) layer.allLocked = false;
        var effects = describe(layer.id, "layerEffects").getObjectValue(s("layerEffects"));
        for (var i = 0; i < keys.length; i++) {
            var key = s(keys[i]), effect;
            if (effects.getType(key) == DescValueType.LISTTYPE) {
                var list = effects.getList(key), updated = new ActionList();
                for (var j = 0, count = list.count; j < count; j++) {
                    effect = list.getObjectValue(j);
                    effect.putBoolean(s("enabled"), false);
                    updated.putObject(list.getObjectType(j), effect);
                }
                effects.putList(key, updated);
            } else {
                effect = effects.getObjectValue(key);
                effect.putBoolean(s("enabled"), false);
                effects.putObject(key, effects.getObjectType(key), effect);
            }
        }
        try { setLayerEffects(layer, effects); }
        catch (error) { throw Error("无法在导出副本中关闭“" + layer.name + "”的图层样式。" + error.message); }
    }

    function isolate(parent, step) {
        var layers = parent.layers, layer = layers[step.index];
        // 副本会继承原稿的多选。修改显隐前先收拢选区，写样式时只选副本中的目标层。
        if ((parent === copy && expected.selectedIds.length > 1) || step.stripStyles) selectOnly(layer);
        var first = step.index - (step.clips || 0);
        for (var i = 0, count = layers.length; i < count; i++) {
            if (i >= first && i <= step.index) continue;
            var sibling = layers[i];
            if (sibling.visible) sibling.visible = false;
        }
        if (!layer.visible) layer.visible = true;
        // 迁移和跳过的效果都只在副本中关闭。
        if (step.stripStyles) disableStyles(layer, step.stripStyles);
        else if ((step.resetOpacity || step.resetBlend) && layer.allLocked) layer.allLocked = false;
        if (step.resetBlend) layer.blendMode = BlendMode.NORMAL;
        if (step.unclip) layer.grouped = false;
        if (step.resetOpacity) layer.opacity = 100;
        if (step.resetFill) layer.fillOpacity = 100;
        if (step.omitted) {
            for (var j = 0; j < step.omitted.length; j++) {
                var item = step.omitted[j], firstIndex = item.path[0];
                var child = firstIndex == step.index ? layer : layers[firstIndex];
                for (var k = 1; k < item.path.length; k++) child = child.layers[item.path[k]];
                selectOnly(child);
                disableStyles(child, item.keys);
            }
        }
        return layer;
    }

    function croppedPng(layer, options) {
        function px(value) { return UnitValue(value, "px"); }

        // 先容纳画布外的内容。向左、上扩展会改变副本原点，向右、下则不会。
        var bounds = layer.bounds;
        var dx = Math.max(0, -Math.floor(bounds[0].as("px")));
        var dy = Math.max(0, -Math.floor(bounds[1].as("px")));
        var right = Math.max(expected.width, Math.ceil(bounds[2].as("px")));
        var bottom = Math.max(expected.height, Math.ceil(bounds[3].as("px")));
        if (dx || dy)
            copy.resizeCanvas(px(expected.width + dx), px(expected.height + dy), AnchorPosition.BOTTOMRIGHT);
        if (right > expected.width || bottom > expected.height)
            copy.resizeCanvas(px(right + dx), px(bottom + dy), AnchorPosition.TOPLEFT);

        // 固定隔离后的可见像素，避免裁剪时蒙版、剪贴链和已渲染样式重新计算。
        var raster = copy.duplicate("TractorTool PNG", true);
        try {
            bounds = raster.activeLayer.bounds;
            var left = Math.floor(bounds[0].as("px")), top = Math.floor(bounds[1].as("px"));
            var width = Math.ceil(bounds[2].as("px")) - left, height = Math.ceil(bounds[3].as("px")) - top;
            // 组内完全透明的图层也占一个层位，保留最小透明素材。
            if (width <= 0 || height <= 0) {
                left = dx;
                top = dy;
                width = height = 1;
            }
            if (left || top || width != right + dx || height != bottom + dy)
                raster.crop([px(left), px(top), px(left + width), px(top + height)]);
            raster.saveAs(file, options, true, Extension.LOWERCASE);
            return { left: left - dx, top: top - dy, width: width, height: height };
        } finally {
            closeCopy(raster, copy);
        }
    }

    // 只在分层副本中操作。蒙版通道取自当前活动层，白色实底的 Alpha 将限定 AE 调整范围。
    function renderMask(route) {
        var layer = copy;
        for (var i = 0; i < route.length; i++) layer = layer.layers[route[i].index];
        selectOnly(layer);
        copy.selection.deselect();
        if (whiteMask(expected)) return false;

        selectOnly(copy.layers[0]);
        var white = copy.artLayers.add(), color = new SolidColor();
        color.rgb.hexValue = "FFFFFF";
        copy.selection.selectAll();
        copy.selection.fill(color, ColorBlendMode.NORMAL, 100, false);
        copy.selection.deselect();
        var request = new ActionDescriptor(), target = new ActionReference(), from = new ActionReference();
        request.putClass(s("new"), s("channel"));
        target.putEnumerated(s("channel"), s("channel"), s("mask"));
        request.putReference(s("at"), target);
        from.putEnumerated(s("channel"), s("channel"), s("mask"));
        from.putIdentifier(s("layer"), layer.id);
        request.putReference(s("using"), from);
        executeAction(s("make"), request, DialogModes.NO);
        if (white.id != copy.layers[0].id || white.grouped) throw Error("无法隔离调整层蒙版。");
        for (var j = 1, count = copy.layers.length; j < count; j++)
            if (copy.layers[j].visible) copy.layers[j].visible = false;
        return true;
    }

    function render() {
        var options = new PNGSaveOptions();
        options.compression = 6;
        options.interlaced = false;
        if (item.mask) {
            if (!renderMask(item.route)) return null;
        } else {
            var layer = copy;
            for (var level = 0; level < item.route.length; level++) layer = isolate(layer, item.route[level]);
            if (!fullCanvas) return croppedPng(layer, options);
        }
        copy.saveAs(file, options, true, Extension.LOWERCASE);
        return { left: 0, top: 0, width: expected.width, height: expected.height };
    }

    var source, result;
    try {
        app.displayDialogs = DialogModes.NO;
        if (copyId === null) {
            checkDocument(expected);
            source = app.activeDocument;
            copy = source.duplicate("TractorTool", false);
            if (copy.id == source.id || app.activeDocument.id != copy.id) throw Error("无法切换到 Photoshop 导出副本。");
            if (batch) saveExportState();
        } else {
            if (!app.documents.length || app.activeDocument.id != copyId || copyId == expected.documentId)
                throw Error("Photoshop 导出副本已切换或关闭，请重新导入。");
            copy = app.activeDocument;
            copy.activeHistoryState = copy.historyStates.getByName(exportStateName);
        }
        result = { bounds: render(), copyId: batch ? copy.id : null };
        return result;
    } finally {
        // 单张或首张失败在本次脚本内收尾。交给调用方后，由批次 finally 统一关闭。
        try {
            if (source && copy && copy.id != source.id && (!batch || !result)) closeCopy(copy, source);
        } finally {
            app.displayDialogs = previous;
        }
    }
}

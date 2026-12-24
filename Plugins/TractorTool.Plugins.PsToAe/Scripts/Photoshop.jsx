function exportLayer(expected, route, path, fullCanvas) {
    checkDocument(expected);
    var source = app.activeDocument, copy = null, s = stringIDToTypeID, previous = app.displayDialogs;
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
        else if (step.resetOpacity && layer.allLocked) layer.allLocked = false;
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
            raster.close(SaveOptions.DONOTSAVECHANGES);
        }
    }

    try {
        app.displayDialogs = DialogModes.NO;
        copy = source.duplicate("TractorTool", false);
        if (copy.id == source.id || app.activeDocument.id != copy.id) throw Error("无法切换到 Photoshop 导出副本。");
        var layer = copy;
        for (var level = 0; level < route.length; level++) layer = isolate(layer, route[level]);

        var options = new PNGSaveOptions();
        options.compression = 6;
        options.interlaced = false;
        if (!fullCanvas) return croppedPng(layer, options);
        copy.saveAs(file, options, true, Extension.LOWERCASE);
        return { left: 0, top: 0, width: expected.width, height: expected.height };
    } finally {
        try {
            if (copy && copy.id != source.id) copy.close(SaveOptions.DONOTSAVECHANGES);
        } finally {
            app.displayDialogs = previous;
            if (app.activeDocument.id != source.id) app.activeDocument = source;
        }
    }
}

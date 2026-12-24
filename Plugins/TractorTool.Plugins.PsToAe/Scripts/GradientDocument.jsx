// AE 通过分层 PSD 读取完整的渐变色标。临时文档只含样式和占位像素。
function exportGradients(expected, plans, path, fullCanvas) {
    checkDocument(expected);
    var source = app.activeDocument, file = new File(path), s = stringIDToTypeID;
    var minX = 0, minY = 0, maxX = expected.width, maxY = expected.height;
    if (file.exists) throw Error("临时渐变文件已存在，请重新导入。");

    function gradient(plan) {
        var desc = describe(plan.id), active = activeEffects(desc);
        var effects = new ActionDescriptor();
        for (var i = 0; i < plan.effects.length; i++) {
            var entry = plan.effects[i], found = active[entry.index];
            if (!found || found.name != entry.name) throw Error("渐变效果已变化，请重新读取所选图层。");
            effects.putObject(s(entry.name), found.type, found.fx);
        }
        var box = desc.getObjectValue(s(desc.hasKey(s("boundsNoEffects")) ? "boundsNoEffects" : "bounds"));
        var bounds = {
            left: box.getUnitDoubleValue(s("left")), top: box.getUnitDoubleValue(s("top")),
            right: box.getUnitDoubleValue(s("right")), bottom: box.getUnitDoubleValue(s("bottom"))
        };
        // 同一份临时 PSD 容纳整批渐变。裁剪模式下不截断画布外的占位层。
        if (!fullCanvas) {
            minX = Math.min(minX, Math.floor(bounds.left));
            minY = Math.min(minY, Math.floor(bounds.top));
            maxX = Math.max(maxX, Math.ceil(bounds.right));
            maxY = Math.max(maxY, Math.ceil(bounds.bottom));
        }
        return { id: plan.id, effects: effects, bounds: bounds };
    }

    // “与图层对齐”依赖内容边界。按原图层的像素范围选区，不改用户的标尺单位。
    function selectBounds(bounds) {
        var left = Math.max(minX, bounds.left) - minX, top = Math.max(minY, bounds.top) - minY;
        var right = Math.min(maxX, bounds.right) - minX, bottom = Math.min(maxY, bounds.bottom) - minY;
        if (left >= right || top >= bottom) {
            temp.selection.selectAll();
            return;
        }
        var c = charIDToTypeID, ref = new ActionReference(), request = new ActionDescriptor();
        ref.putProperty(c("Chnl"), c("fsel"));
        request.putReference(c("null"), ref);
        var rect = new ActionDescriptor();
        rect.putUnitDouble(c("Left"), c("#Pxl"), left);
        rect.putUnitDouble(c("Top "), c("#Pxl"), top);
        rect.putUnitDouble(c("Rght"), c("#Pxl"), right);
        rect.putUnitDouble(c("Btom"), c("#Pxl"), bottom);
        request.putObject(c("T   "), c("Rctn"), rect);
        executeAction(c("setd"), request, DialogModes.NO);
    }

    var temp = null, previous = app.displayDialogs;
    try {
        // 必须在切换活动文档前读完原图层，图层 ID 只在对应文档内有效。
        var styles = [], lastError = "";
        for (var i = 0; i < plans.length; i++) {
            try { styles.push(gradient(plans[i])); }
            catch (error) { lastError = error.message; }
        }
        if (!styles.length) throw Error(lastError);
        app.displayDialogs = DialogModes.NO;
        temp = app.documents.add(UnitValue(maxX - minX, "px"), UnitValue(maxY - minY, "px"), source.resolution, "TractorTool",
            NewDocumentMode.RGB, DocumentFill.TRANSPARENT, 1, BitsPerChannelType.EIGHT);
        if (temp.id == source.id || app.activeDocument.id != temp.id) throw Error("无法切换到临时渐变文档。");

        var white = new SolidColor();
        white.rgb.hexValue = "FFFFFF";
        // 保留一个空层以便单个渐变也能作为分层文档导入。只给成功的占位层命名。
        temp.activeLayer.visible = false;
        var written = 0;
        for (var j = 0; j < styles.length; j++) {
            var layer = temp.artLayers.add();
            try {
                selectBounds(styles[j].bounds);
                temp.selection.fill(white, ColorBlendMode.NORMAL, 100, false);
                temp.selection.deselect();
                setLayerEffects(layer, styles[j].effects);
                layer.name = "TT_G_" + styles[j].id;
                written++;
            } catch (error) {
                lastError = error.message;
                layer.remove();
            }
        }
        if (!written) throw Error(lastError);

        // 仅对本次保存启用兼容性，不修改 Photoshop 的全局保存偏好。
        var save = new ActionDescriptor(), format = new ActionDescriptor();
        format.putBoolean(s("maximizeCompatibility"), true);
        save.putObject(s("as"), s("photoshop35Format"), format);
        save.putPath(s("in"), file);
        save.putInteger(s("documentID"), temp.id);
        save.putBoolean(s("copy"), true);
        executeAction(s("save"), save, DialogModes.NO);
        if (!file.exists) throw Error("Photoshop 未生成临时渐变文件。");
        return "";
    } catch (error) {
        return "导出渐变效果失败。" + error.message;
    } finally {
        try {
            if (temp && temp.id != source.id) temp.close(SaveOptions.DONOTSAVECHANGES);
        } finally {
            app.displayDialogs = previous;
            if (app.activeDocument.id != source.id) app.activeDocument = source;
        }
    }
}

function fromEffectDocument(item, key) {
    return item instanceof FootageItem && item.file && item.file.fsName.toLowerCase() == key;
}

function effectDocumentInUse(path) {
    var key = new File(path).fsName.toLowerCase(), project = app.project;
    for (var i = 1; i <= project.numItems; i++)
        if (fromEffectDocument(project.item(i), key)) return true;
    return false;
}

// 从同一份分层 PSD 取得渐变样式与调整效果。复制前换成正式素材，避免依赖临时 PSD。
function openEffectDocument(path) {
    var project = app.project, file = new File(path);
    var key = file.fsName.toLowerCase(), existing = {}, layers = {};
    var comps = [], footage = [], folders = [];
    function usesGradient(group, name) {
        if (name == "gradientFill") return true;
        // 发光还可以使用纯色。无法确认时只停用这一项。
        try { return group.property(name + "/AEColorChoice").value == 2; }
        catch (_) { return false; }
    }
    function checkAdjustment(layer, plan) {
        var effects = layer.property("ADBE Effect Parade");
        if (!layer.adjustmentLayer || !layer.effectsActive || !effects || effects.numProperties != 1)
            throw Error("AE 未保留独立的调整效果。");
        var effect = effects.property(1), levels = /^ADBE Easy Levels2?$/;
        if (!effect.enabled || (effect.matchName != plan.matchName &&
            !(levels.test(effect.matchName) && levels.test(plan.matchName))))
            throw Error("AE 调整效果已停用或类型与预期不符。");
        return { layer: layer };
    }
    function checkGradients(layer, plan) {
        var styles = layer.property("ADBE Layer Styles"), missing = {}, kept = 0;
        for (var i = 0; i < plan.effects.length; i++) {
            var name = plan.effects[i].name, group = styles && styles.property(name + "/enabled");
            if (!group || !group.canSetEnabled || !group.enabled) missing[name] = true;
            else if (usesGradient(group, name)) kept++;
            else {
                group.enabled = false;
                missing[name] = true;
            }
        }
        if (!kept) throw Error("未读到可编辑的渐变效果，请检查 PSD 导入选项。");
        return { layer: layer, missing: missing };
    }
    function copyLayer(container, source, carrier, plan, check) {
        var count = container.numLayers;
        var previousTop = count ? container.layer(1).id : null;
        try {
            if (!carrier) throw Error("临时 PSD 中缺少对应的效果图层。");
            carrier.replaceSource(source, false);
            // AE 23 可能在当前选中层旁边插入，尤其是连续复制多个调整层时。
            clearLayerSelection(container);
            carrier.copyToComp(container);
            if (container.numLayers != count + 1 || (count && container.layer(2).id != previousTop))
                throw Error("AE 未能在顶部复制效果图层。");
            var layer = container.layer(1);
            if (!layer.source || layer.source.id != source.id) throw Error("AE 复制后的素材与预期不符。");
            return check(layer, plan);
        } catch (error) {
            // 只有确认撤回 copyToComp 的新层后，才能按单项失败继续。
            if (container.numLayers == count + 1 && (!count || container.layer(2).id == previousTop))
                container.layer(1).remove();
            if (container.numLayers != count) throw Error("无法确认效果图层已撤回，请检查 AE 合成。");
            return { error: error.message || error.toString() };
        }
    }
    function add(container, source, plan) {
        return copyLayer(container, source, layers["TT_G_" + plan.id], plan, checkGradients);
    }
    function addAdjustment(container, source, plan) {
        return copyLayer(container, source, layers["TT_A_" + plan.id], plan, checkAdjustment);
    }
    function dispose() {
        var incomplete = false;
        function clear(items) {
            for (var i = items.length - 1; i >= 0; i--) {
                var item = items[i];
                try {
                    if (item instanceof FolderItem ? item.numItems : item.usedIn.length) incomplete = true;
                    else item.remove();
                } catch (_) { incomplete = true; }
            }
        }
        clear(comps);
        clear(footage);
        clear(folders);
        if (effectDocumentInUse(path)) throw Error("AE 工程仍在引用临时效果 PSD，请检查项目面板。");
        if (incomplete) throw Error("未能完全清理临时合成、素材或文件夹，请检查 AE 项目面板。");
    }

    for (var i = 1; i <= project.numItems; i++) existing[project.item(i).id] = true;
    var failure = null;
    try {
        if (!file.exists) throw Error("找不到临时效果 PSD。");
        var options = new ImportOptions(file);
        options.sequence = false;
        if (!options.canImportAs(ImportAsType.COMP)) throw Error("AE 无法将临时 PSD 作为分层合成导入。");
        options.importAs = ImportAsType.COMP;
        var comp = project.importFile(options);
        if (!(comp instanceof CompItem) || existing[comp.id]) throw Error("AE 未创建独立的临时合成。");
        for (var n = 1; n <= comp.numLayers; n++) {
            var layer = comp.layer(n), match = /^(TT_[GA]_-?\d+)(?:\/|$)/.exec(layer.name);
            if (match) layers[match[1]] = layer;
        }
    } catch (error) {
        failure = error.message || error.toString();
    }
    // 只记录这一次同步导入的差集，导入中途抛错也可能已创建部分项目。
    for (var j = 1; j <= project.numItems; j++) {
        var item = project.item(j);
        if (existing[item.id]) continue;
        if (item instanceof CompItem) comps.push(item);
        else if (fromEffectDocument(item, key)) footage.push(item);
        else if (item instanceof FolderItem) folders.push(item);
    }
    if (failure) {
        dispose();
        return { error: failure };
    }
    return { add: add, addAdjustment: addAdjustment, dispose: dispose };
}

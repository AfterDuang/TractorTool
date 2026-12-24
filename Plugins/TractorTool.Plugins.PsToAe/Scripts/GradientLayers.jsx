function fromGradientPsd(item, key) {
    return item instanceof FootageItem && item.file && item.file.fsName.toLowerCase() == key;
}

function gradientInUse(path) {
    var key = new File(path).fsName.toLowerCase(), project = app.project;
    for (var i = 1; i <= project.numItems; i++)
        if (fromGradientPsd(project.item(i), key)) return true;
    return false;
}

// 渐变色标由 AE 的 PSD 导入器读取。临时合成只提供样式，不作为最终图层的素材。
function openGradients(path) {
    var project = app.project, file = new File(path);
    var key = file.fsName.toLowerCase(), existing = {}, layers = {};
    var comps = [], footage = [], folders = [];
    function usesGradient(group, name) {
        if (name == "gradientFill") return true;
        // 发光还可以使用纯色。无法确认时只停用这一项。
        try { return group.property(name + "/AEColorChoice").value == 2; }
        catch (_) { return false; }
    }
    function add(container, source, plan) {
        var carrier = layers[plan.id], count = container.numLayers;
        var previousTop = count ? container.layer(1).id : null;
        try {
            if (!carrier) throw Error("PS 导出或 AE 导入时未得到对应的渐变图层。");
            carrier.replaceSource(source, false);
            carrier.copyToComp(container);
            if (container.numLayers != count + 1) throw Error("AE 未能复制渐变图层。");
            var layer = container.layer(1);
            if (!layer.source || layer.source.id != source.id) throw Error("AE 复制后的素材与预期不符。");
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
        } catch (error) {
            // 只有确认撤回 copyToComp 的新层后，才能改为普通素材。
            if (container.numLayers == count + 1 && (!count || container.layer(2).id == previousTop))
                container.layer(1).remove();
            if (container.numLayers != count) throw Error("无法确认渐变图层已撤回，请检查 AE 合成。");
            return { error: error.message || error.toString() };
        }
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
        if (gradientInUse(path)) throw Error("AE 工程仍在引用临时渐变 PSD，请检查项目面板。");
        if (incomplete) throw Error("未能完全清理临时渐变合成或文件夹，请检查 AE 项目面板。");
    }

    for (var i = 1; i <= project.numItems; i++) existing[project.item(i).id] = true;
    var failure = null;
    try {
        if (!file.exists) throw Error("找不到临时渐变 PSD。");
        var options = new ImportOptions(file);
        options.sequence = false;
        if (!options.canImportAs(ImportAsType.COMP)) throw Error("AE 无法将渐变 PSD 作为分层合成导入。");
        options.importAs = ImportAsType.COMP;
        var comp = project.importFile(options);
        if (!(comp instanceof CompItem) || existing[comp.id]) throw Error("AE 未创建独立的渐变合成。");
        for (var n = 1; n <= comp.numLayers; n++) {
            var layer = comp.layer(n), match = /^TT_G_(-?\d+)(?:\/|$)/.exec(layer.name);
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
        else if (fromGradientPsd(item, key)) footage.push(item);
        else if (item instanceof FolderItem) folders.push(item);
    }
    if (failure) {
        dispose();
        return { error: failure };
    }
    return { add: add, dispose: dispose };
}

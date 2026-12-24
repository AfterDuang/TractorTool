function clearLayerSelection(comp) {
    var selected = comp.selectedLayers;
    for (var i = 0; i < selected.length; i++) selected[i].selected = false;
}

function selectLayers(comp, layers) {
    comp.openInViewer().setActive();
    clearLayerSelection(comp);
    for (var j = 0; j < layers.length; j++) layers[j].selected = true;
}

function warnEffect(warnings, name, style, reason) {
    var message = String(reason.message || reason).replace(/。$/, "");
    warnings.push("“" + name + "” · " + style + "已忽略（" + message + "）");
}

function applyStyles(comp, layer, styles, warnings) {
    // 渐变色标通过 PSD 传递。其余效果使用 AE 原生菜单和稳定的属性名。
    var commands = {
        dropShadow: [9000, "投影"], innerShadow: [9001, "内阴影"], outerGlow: [9002, "外发光"],
        innerGlow: [9003, "内发光"], bevelEmboss: [9004, "斜面和浮雕"], chromeFX: [9005, "光泽"],
        solidFill: [9006, "颜色叠加"], frameFX: [9008, "描边"]
    };
    function checkSelection() {
        var selected = comp.selectedLayers;
        if (!app.project.activeItem || app.project.activeItem.id != comp.id ||
            !app.activeViewer || app.activeViewer.type != ViewerType.VIEWER_COMPOSITION ||
            selected.length != 1 || selected[0].id != layer.id)
            throw Error("无法定位 AE 样式目标。请保持合成打开并重试。");
    }
    function write(prop, value) {
        if (!prop) throw Error("当前 AE 版本缺少所需参数。");
        prop.setValue(value);
        var actual = prop.value;
        if (value instanceof Array) {
            for (var i = 0; i < value.length; i++)
                if (Math.abs(value[i] - actual[i]) > 0.0001) throw Error("AE 样式颜色超出范围。");
        } else if (Math.abs(value - actual) > 0.0001) {
            throw Error("AE 无法保留样式参数 " + prop.name + "。");
        }
    }

    function effect(key) {
        var root = layer.property("ADBE Layer Styles");
        return root && root.property(key + "/enabled");
    }
    function blendOptions() {
        return layer.property("ADBE Layer Styles").property("ADBE Blend Options Group");
    }
    var initialized = false, menuError = null;
    for (var key in commands) {
        if (!commands.hasOwnProperty(key) || !styles.hasOwnProperty(key)) continue;
        if (!initialized) {
            selectLayers(comp, [layer]);
            checkSelection();
            try {
                if (app.findMenuCommandId("图层样式") != 3739 && app.findMenuCommandId("Layer Styles") != 3739)
                    throw Error("无法确认 AE 图层样式菜单。");
                app.executeCommand(3739);
            } catch (error) { menuError = error; }
            initialized = true;
        }
        checkSelection();
        var command = commands[key], values = styles[key];
        if (menuError) {
            warnEffect(warnings, layer.name, command[1], menuError);
            continue;
        }
        try {
            app.executeCommand(command[0]);
            checkSelection();
            var group = effect(key);
            if (!group || !group.canSetEnabled || !group.enabled)
                throw Error("AE 未能创建此样式。");
            var missing = [], written = 0;
            for (var prop in values) {
                if (!values.hasOwnProperty(prop)) continue;
                var parameter = null;
                try {
                    parameter = group.property(key + "/" + prop);
                    write(parameter, values[prop]);
                    written++;
                } catch (_) { missing.push(parameter ? parameter.name : prop); }
            }
            if (!written) throw Error("AE 未能写入样式参数。");
            if (missing.length) warnings.push("“" + layer.name + "” · " + command[1] + "需核对参数 " + missing.join("、"));
        } catch (error) {
            // 目标错位或无法关闭写到一半的效果，不能当作普通兼容性问题继续。
            checkSelection();
            var failed = effect(key);
            if (failed && failed.canSetEnabled && failed.enabled) {
                failed.enabled = false;
                if (failed.enabled) throw Error("无法停用“" + layer.name + "”未完整写入的" + command[1] + "。");
            }
            warnEffect(warnings, layer.name, command[1], error);
        }
    }
    if (styles.globalAngle !== undefined) {
        try { write(blendOptions().property("ADBE Global Angle2"), styles.globalAngle); }
        catch (_) { warnings.push("“" + layer.name + "” · 全局光未完整迁移，请核对光照角度"); }
    }
    if (styles.fillOpacity !== undefined) {
        try {
            write(blendOptions().property("ADBE Adv Blend Group").property("ADBE Layer Fill Opacity2"), styles.fillOpacity);
        } catch (_) {
            // PS 底图已恢复为完全填充，不能让零填充的实色内容意外显现。
            warnings.push("“" + layer.name + "”无法单独设置填充，已折算到图层不透明度，请核对样式");
            return styles.fillOpacity / 100;
        }
    }
    return 1;
}

function addNumericAdjustment(container, source, plan) {
    var layer = container.layers.add(source, container.duration);
    try {
        layer.adjustmentLayer = true;
        var effect = layer.property("ADBE Effect Parade").addProperty(plan.matchName);
        for (var i = 0; i < plan.values.length; i++) {
            var index = (plan.first || 1) + i;
            var prop = effect.property(plan.matchName + "-" + ("000" + index).slice(-4));
            if (!prop) throw Error("AE 缺少调整参数。");
            prop.setValue(plan.values[i]);
            if (Math.abs(prop.value - plan.values[i]) > 0.0001)
                throw Error("无法保留参数“" + prop.name + "”。");
        }
        return { layer: layer };
    } catch (error) {
        layer.remove();
        return { error: error.message || error.toString() };
    }
}

function importLayers(target, tree, files, folderName, effectPath) {
    // 返回结构化回执表示临时文件可以释放。仍有引用或通信中断时，调用方会保留文件。
    var warnings = [];
    try {
        return placeLayers(target, tree, files, folderName, effectPath, warnings);
    } catch (error) {
        if (effectPath && effectDocumentInUse(effectPath)) throw error;
        return { count: 0, error: error.message || error.toString(), warnings: warnings };
    }
}

function placeLayers(target, tree, files, folderName, effectPath, warnings) {
    var current = readTarget(), project = app.project, comp = project.activeItem;
    if (current.application != target.application || current.projectPath != target.projectPath || current.compId != target.compId ||
        current.width != target.width || current.height != target.height)
        throw Error("AE 工程或当前合成已改变。请切回目标合成后重新导入。");

    var originalSelection = comp.selectedLayers, created = [], topLayers = [], skipped = 0, folder, effects, solid;
    function own(item) {
        created.push(item);
        return item;
    }
    function assetFolder() {
        var root = project.rootFolder;
        for (var i = 1; i <= root.numItems; i++) {
            var item = root.item(i);
            if (item instanceof FolderItem && item.name == folderName) return item;
        }
        // 回滚只能移除本次新建的文件夹，复用的文件夹不登记到 created。
        return own(root.items.addFolder(folderName));
    }
    function importPng(asset) {
        var file = new File(asset.path);
        if (!file.exists) throw Error("找不到刚导出的 PNG，请检查素材目录。");
        var options = new ImportOptions(file);
        options.sequence = false;
        options.importAs = ImportAsType.FOOTAGE;
        var footage = own(project.importFile(options));
        footage.parentFolder = folder;
        if (footage.width != asset.bounds.width || footage.height != asset.bounds.height)
            throw Error("素材尺寸与 Photoshop 导出尺寸不符，请检查“" + file.name + "”。");
        if (footage.mainSource.hasAlpha) footage.mainSource.alphaMode = AlphaMode.STRAIGHT;
        return footage;
    }
    function createLayer(container, source, node) {
        var plan = node.styles && node.styles.gradients;
        if (plan) {
            var result = effects.add ? effects.add(container, source, plan) : effects;
            for (var i = 0; i < plan.effects.length; i++) {
                var effect = plan.effects[i];
                if (!result.layer || result.missing[effect.name])
                    warnEffect(warnings, node.name, effect.label, result.error || "AE 未保留此渐变样式");
            }
            if (result.layer) return result.layer;
        }
        return container.layers.add(source, container.duration);
    }

    // 全白蒙版与无蒙版的调整层共用一份实色素材。局部调整直接使用蒙版 PNG 的 Alpha。
    function adjustmentLayer(container, node) {
        var plan = node.adjustment, asset = files[node.fileIndex], source;
        if (asset) source = importPng(asset);
        else {
            if (!solid) {
                var before = project.numItems;
                var temp = container.layers.addSolid([1, 1, 1], "调整层", tree.width, tree.height, 1, container.duration);
                solid = own(temp.source);
                temp.remove();
                // addSolid 首次调用可能同时新建“纯色”文件夹。仅撤回本次自动创建且已清空的目录。
                var parent = solid.parentFolder;
                solid.parentFolder = folder;
                if (project.numItems == before + 2 && parent.numItems == 0) parent.remove();
            }
            source = solid;
        }
        var result = plan.values ? addNumericAdjustment(container, source, plan) :
            (effects.addAdjustment ? effects.addAdjustment(container, source, plan) : effects);
        if (!result.layer) warnEffect(warnings, node.name, plan.label, result.error);
        return result.layer;
    }

    function addLayers(container, nodes) {
        // AE 每次插入到最上方，每一级都从 PS 最底层开始。
        for (var i = nodes.length - 1; i >= 0; i--) {
            var node = nodes[i], layer = null, source, left = 0, top = 0;
            if (node.adjustment) {
                layer = adjustmentLayer(container, node);
            } else if (node.children) {
                source = own(folder.items.addComp(node.name, tree.width, tree.height, 1, comp.duration, comp.frameRate));
                addLayers(source, node.children);
                if (source.numLayers) layer = createLayer(container, source, node);
            } else {
                var asset = files[node.fileIndex];
                layer = createLayer(container, importPng(asset), node);
                left = asset.bounds.left;
                top = asset.bounds.top;
            }
            if (!layer) {
                if (container === comp) skipped++;
                continue;
            }
            own(layer);
            source = layer.source;
            layer.name = node.name;
            layer.startTime = 0;
            layer.inPoint = 0;
            layer.outPoint = container.duration;
            // 各级预合成共用 PS 画布坐标，只给 PNG 补裁剪偏移。奇数边长保留半像素。
            var center = [source.width / 2, source.height / 2];
            layer.anchorPoint.setValue(center);
            layer.position.setValue([left + center[0], top + center[1]]);
            if (node.collapse) layer.collapseTransformation = true;
            var fill = node.styles ? applyStyles(container, layer, node.styles, warnings) : 1;
            if (node.blendMode) {
                var mode = BlendingMode[node.blendMode];
                if (mode === undefined) throw Error("AE 不支持“" + node.name + "”的混合模式 " + node.blendMode + "。");
                layer.blendingMode = mode;
                if (layer.blendingMode != mode) throw Error("AE 未保留“" + node.name + "”的混合模式。");
            }
            if (node.clipped) layer.preserveTransparency = true;
            layer.opacity.setValue(node.opacity * fill);
            layer.enabled = node.visible;
            if (container === comp) topLayers.push(layer);
        }
    }

    app.beginUndoGroup("PS图层导入AE");
    try {
        folder = assetFolder();
        effects = effectPath ? openEffectDocument(effectPath) :
            { error: tree.effectError || "没有可用的临时效果 PSD。" };
        try { addLayers(comp, tree.items); }
        finally { if (effects.dispose) effects.dispose(); }
        if (!topLayers.length) throw Error("没有可导入的图层，请核对调整效果。");
        // 某个调整效果无法创建时，只清理本次未被采用的素材或空预合成。
        if (warnings.length) {
            for (var i = created.length - 1; i >= 0; i--) {
                var item = created[i];
                if ((item instanceof FootageItem || item instanceof CompItem) && !item.usedIn.length) {
                    item.remove();
                    created.splice(i, 1);
                }
            }
        }
        selectLayers(comp, topLayers);
        return { count: topLayers.length, skipped: skipped, error: null, warnings: warnings };
    } catch (error) {
        var incomplete = false;
        for (var n = created.length - 1; n >= 0; n--) {
            try {
                if (created[n] instanceof FolderItem && created[n].numItems) incomplete = true;
                else created[n].remove();
            } catch (_) { incomplete = true; }
        }
        try { selectLayers(comp, originalSelection); }
        catch (_) { incomplete = true; }
        if (incomplete) throw Error(error.message + " 未能完全恢复 AE 工程或图层选择，请检查结果。");
        throw error;
    } finally {
        app.endUndoGroup();
    }
}

function selectLayers(comp, layers) {
    comp.openInViewer().setActive();
    var selected = comp.selectedLayers;
    for (var i = 0; i < selected.length; i++) selected[i].selected = false;
    for (var j = 0; j < layers.length; j++) layers[j].selected = true;
}

function warnStyle(warnings, name, style, reason) {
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
            warnStyle(warnings, layer.name, command[1], menuError);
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
            warnStyle(warnings, layer.name, command[1], error);
        }
    }
    if (styles.globalAngle !== undefined) {
        try {
            write(blendOptions().property("ADBE Global Angle2"), styles.globalAngle);
            if (styles.globalAltitude !== undefined)
                write(blendOptions().property("ADBE Global Altitude2"), styles.globalAltitude);
        } catch (_) { warnings.push("“" + layer.name + "” · 全局光未完整迁移，请核对光照角度"); }
    }
    if (styles.fillOpacity !== undefined) {
        try {
            write(blendOptions().property("ADBE Adv Blend Group").property("ADBE Layer Fill Opacity2"), styles.fillOpacity);
        } catch (error) { warnStyle(warnings, layer.name, "填充不透明度", error); }
    }
}

function importLayers(target, tree, files, folderName, gradientPath) {
    // 返回结构化回执表示临时文件可以释放。仍有引用或通信中断时，调用方会保留文件。
    var warnings = [];
    try {
        var count = placeLayers(target, tree, files, folderName, gradientPath, warnings);
        return { count: count, error: null, warnings: warnings };
    } catch (error) {
        if (gradientPath && gradientInUse(gradientPath)) throw error;
        return { count: 0, error: error.message || error.toString(), warnings: warnings };
    }
}

function placeLayers(target, tree, files, folderName, gradientPath, warnings) {
    var current = readTarget(), project = app.project, comp = project.activeItem;
    if (current.application != target.application || current.projectPath != target.projectPath || current.compId != target.compId ||
        current.width != target.width || current.height != target.height)
        throw Error("AE 工程或当前合成已改变。请切回目标合成后重新导入。");

    var originalSelection = comp.selectedLayers, created = [], topLayers = [], folder, gradients;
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
            var result = gradients.add ? gradients.add(container, source, plan) : gradients;
            for (var i = 0; i < plan.effects.length; i++) {
                var effect = plan.effects[i];
                if (!result.layer || result.missing[effect.name])
                    warnStyle(warnings, node.name, effect.label, result.error || "AE 未保留此渐变样式");
            }
            if (result.layer) return result.layer;
        }
        return container.layers.add(source, container.duration);
    }
    function addLayers(container, nodes) {
        // AE 每次插入到最上方，每一级都从 PS 最底层开始。
        for (var i = nodes.length - 1; i >= 0; i--) {
            var node = nodes[i], source, left = 0, top = 0;
            if (node.children) {
                source = own(folder.items.addComp(node.name, tree.width, tree.height, 1, comp.duration, comp.frameRate));
                addLayers(source, node.children);
            } else {
                var asset = files[node.fileIndex];
                source = importPng(asset);
                left = asset.bounds.left;
                top = asset.bounds.top;
            }
            var layer = own(createLayer(container, source, node));
            layer.name = node.name;
            layer.startTime = 0;
            layer.inPoint = 0;
            layer.outPoint = container.duration;
            // 各级预合成共用 PS 画布坐标，只给 PNG 补裁剪偏移。奇数边长保留半像素。
            var center = [source.width / 2, source.height / 2];
            layer.anchorPoint.setValue(center);
            layer.position.setValue([left + center[0], top + center[1]]);
            if (node.styles) applyStyles(container, layer, node.styles, warnings);
            if (node.clipped) layer.preserveTransparency = true;
            layer.opacity.setValue(node.opacity);
            layer.enabled = node.visible;
            if (container === comp) topLayers.push(layer);
        }
    }

    app.beginUndoGroup("PS图层导入AE");
    try {
        folder = assetFolder();
        gradients = gradientPath ? openGradients(gradientPath) :
            { error: tree.gradientError || "没有可用的渐变 PSD。" };
        try { addLayers(comp, tree.items); }
        finally { if (gradients.dispose) gradients.dispose(); }
        selectLayers(comp, topLayers);
        return topLayers.length;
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

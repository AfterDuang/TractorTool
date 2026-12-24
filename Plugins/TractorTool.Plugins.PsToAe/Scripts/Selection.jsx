// 只读阶段生成 AE 层级和 PS 导出路径。路径按面板索引记录，文档副本的层 ID 可能不同。
function readSelection(splitGroups, editableStyles, fullCanvas) {
    var doc = documentSnapshot(), s = stringIDToTypeID, selected = {};
    var items = [], files = [], notes = [], gradients = [], warnings = [];
    var descriptors = {}, remaining = doc.selectedIds.length;
    for (var i = 0; i < doc.selectedIds.length; i++) selected[doc.selectedIds[i]] = true;

    // 同一层可能先参与剪贴或背景判断，再用于生成导出计划。只在本次只读遍历中复用。
    function description(layer) {
        var id = layer.id;
        if (!descriptors[id]) {
            descriptors[id] = describe(id);
            // 父组计划已覆盖的选中子层也算遍历过，无需再等它成为独立项。
            if (selected[id]) remaining--;
        }
        return descriptors[id];
    }

    function flag(desc, key) {
        var id = s(key);
        return desc.hasKey(id) && desc.getBoolean(id);
    }

    function inspect(layer, index) {
        var desc = description(layer);
        if (flag(desc, "artboardEnabled")) throw Error("暂不支持画板，请先转换为普通文档。");
        var mode = layer.blendMode;
        return {
            layer: layer, index: index, desc: desc, group: layer.typename == "LayerSet",
            visible: layer.visible, opacity: layer.opacity, clipped: flag(desc, "group"),
            passThrough: mode == BlendMode.PASSTHROUGH,
            mask: flag(desc, "hasUserMask") || flag(desc, "hasVectorMask"),
            backdrop: desc.getInteger(s("layerKind")) == 2 ||
                (mode != BlendMode.NORMAL && mode != BlendMode.PASSTHROUGH)
        };
    }

    function node(name, visible) {
        return { name: name, visible: visible, opacity: 100, clipped: false, styles: null, children: null, fileIndex: null };
    }

    function png(output, route) {
        output.fileIndex = files.length;
        files.push({ name: output.name, route: route });
    }

    // 穿透组内的调整层可能影响组外照片。自下而上找出需要一起交给 PS 渲染的背景。
    function inspectChildren(info) {
        var layers = info.layer.layers, below = false;
        info.children = [];
        for (var i = layers.length - 1; i >= 0; i--) {
            var child = inspect(layers[i], i);
            info.children[i] = child;
            if (child.group && child.passThrough) inspectChildren(child);
            if (child.clipped) continue;
            if (child.backdrop || child.affectsBelow) {
                if (child.backdrop || (below && child.visible)) info.mergeBackground = true;
                if (child.visible) info.affectsBelow = true;
            }
            if (child.visible) below = true;
        }
    }

    // 合成组内像素或复杂剪贴链时，部分子层不再有独立的 AE 目标。
    // 只记录需要移除的样式，导出时在副本中按相同的面板索引处理。
    function omitNestedStyles(step, layer, path) {
        if (!layer.visible) return;
        var active = activeEffects(description(layer));
        if (active.length) {
            if (!step.omitted) step.omitted = [];
            step.omitted.push({ path: path, keys: effectKeys(active) });
            var names = [];
            for (var j = 0; j < active.length; j++) names.push(styleNames[active[j].name] || active[j].name);
            warnings.push("“" + layer.name + "”没有独立的 AE 图层，已忽略" + names.join("、"));
        }
        if (layer.typename == "LayerSet") {
            var layers = layer.layers;
            for (var i = 0, count = layers.length; i < count; i++) omitNestedStyles(step, layers[i], path.concat(i));
        }
    }

    function plan(info, parentPath, top, clipCount) {
        var layer = info.layer, output = node(layer.name, top || info.visible);
        var active = activeEffects(info.desc);
        if (top && !info.group && info.visible && !active.length) {
            var bounds = layer.bounds;
            var left = bounds[0].as("px"), topEdge = bounds[1].as("px");
            var right = bounds[2].as("px"), bottom = bounds[3].as("px");
            if (right <= left || bottom <= topEdge)
                throw Error("“" + output.name + "”没有可导出的内容。");
            if (fullCanvas && (right <= 0 || bottom <= 0 || left >= doc.width || topEdge >= doc.height))
                throw Error("“" + output.name + "”在画布内没有可导出的内容。");
        }
        var step = { index: info.index, clips: clipCount };
        var route = parentPath.concat(step), reason = clipCount ? "复杂剪贴链" : "";
        if (active.length && editableStyles) {
            // 无法迁移的效果同样从副本移除，不让它改变 PNG 轮廓或阻止组分层。
            step.stripStyles = effectKeys(active);
            var mapped = mapStyles(info, active, warnings);
            if (mapped) {
                output.styles = mapped.values;
                if (output.styles.gradients) gradients.push(output.styles.gradients);
                var fill = info.group ? 100 : layer.fillOpacity;
                if (fill != 100) {
                    output.styles.fillOpacity = fill;
                    step.resetFill = true;
                }
                notes.push("“" + output.name + "”计划在 AE 中重建 · " + mapped.labels.join("、"));
            }
        } else if (active.length && !reason) reason = "已关闭可编辑样式";
        if (info.clipped) output.clipped = step.unclip = true;
        if (editableStyles && clipCount) {
            var siblings = layer.parent.layers;
            for (var n = info.index - clipCount; n < info.index; n++)
                omitNestedStyles(step, siblings[n], [n]);
        }

        if (info.group && splitGroups && !reason) {
            if (info.mask) reason = "组蒙版";
            else if (info.opacity != 100 && layer.allLocked) reason = "锁定组透明度";
            else {
                if (!info.children) inspectChildren(info);
                if (info.mergeBackground) reason = "调整层或依赖背景的混合模式";
            }
        }
        if (reason) notes.push("“" + output.name + "”由 PS 合成（" + reason + "）");
        var split = info.group && splitGroups && !reason;
        if (info.opacity != 100 && (output.styles || split)) {
            output.opacity = info.opacity;
            step.resetOpacity = true;
        }
        if (split) {
            output.children = planChildren(info.children, route);
        } else if (info.group) {
            if (editableStyles) {
                var children = layer.layers;
                for (var j = 0, count = children.length; j < count; j++)
                    omitNestedStyles(step, children[j], [info.index, j]);
            }
            var image = node(output.name, true);
            png(image, route);
            output.children = [image];
        } else {
            png(output, route);
        }
        return output;
    }

    function canSeparateClip(chain, first, base) {
        for (var i = first; i <= base; i++) {
            var info = chain[i];
            if (info.backdrop || (info.clipped && (info.group || info.layer.allLocked))) return false;
            if (info.opacity != 100) return false;
            if (!editableStyles && activeEffects(info.desc).length) return false;
        }
        return true;
    }

    function planChildren(children, route) {
        var result = [];
        for (var first = 0; first < children.length;) {
            var base = first;
            while (base < children.length && children[base].clipped) base++;
            if (base == children.length) throw Error("剪贴图层缺少基底，请先在 Photoshop 中整理该组。");
            if (base == first || !canSeparateClip(children, first, base)) {
                result.push(plan(children[base], route, false, base - first));
            } else {
                // AE 保留透明度会读取下方所有层。下方还有无关图层时，单独隔离这条剪贴链。
                var target = result;
                if (base + 1 < children.length) {
                    var clip = node(children[base].layer.name + " · 剪贴", true);
                    result.push(clip);
                    target = clip.children = [];
                }
                for (var j = first; j <= base; j++) target.push(plan(children[j], route, false, 0));
            }
            first = base + 1;
        }
        return result;
    }

    function standalone(layers, index, ancestorStep) {
        var info = inspect(layers[index], index), layer = info.layer;
        var help = "。请改选包含相关内容的完整组，或先在 Photoshop 副本中合并。";
        if (info.clipped || info.backdrop)
            throw Error("“" + layer.name + "”依赖下方图层" + help);
        if (ancestorStep) {
            var active = activeEffects(info.desc);
            if (info.opacity != 100 || info.mask || (active.length && !editableStyles))
                throw Error("上级组“" + layer.name + "”包含透明度、蒙版或样式" + help);
            if (active.length) {
                ancestorStep.stripStyles = effectKeys(active);
                warnings.push("未选择上级组“" + layer.name + "”，已忽略该组自身的样式");
            }
        }
        for (var n = index - 1; n >= 0; n--) {
            var above = layers[n];
            if (!flag(description(above), "group")) break;
            if (above.visible) throw Error("“" + layer.name + "”是剪贴基底" + help);
        }
        return info;
    }

    // 首次命中子层时才检查祖先，同组后续选择复用路径。选中组直接交给 plan，不再单独导入子层。
    function visit(parent, ancestors) {
        var layers = parent.layers, path = [];
        for (var n = 0, count = layers.length; n < count && remaining; n++) {
            var layer = layers[n];
            if (!selected[layer.id]) {
                if (layer.typename == "LayerSet") visit(layer, ancestors.concat({ layers: layers, index: n }));
                continue;
            }
            while (path.length < ancestors.length) {
                var group = ancestors[path.length];
                if (!group.step) {
                    group.step = { index: group.index };
                    standalone(group.layers, group.index, group.step);
                }
                path.push(group.step);
            }
            items.push(plan(standalone(layers, n), path, true, 0));
        }
    }
    visit(app.activeDocument, []);
    if (!items.length) throw Error("无法读取选中的图层，请重新选择。");
    if (!files.length) throw Error("所选组中没有可导出的图层。");
    if (gradients.length) notes.push("本次渐变效果共用一份临时 PSD，导入成功后清理。");
    return { document: doc, items: items, files: files, notes: notes, gradients: gradients, warnings: warnings };
}

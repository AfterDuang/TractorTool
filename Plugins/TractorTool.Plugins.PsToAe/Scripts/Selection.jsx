// 只读阶段生成 AE 层级和 PS 导出路径。路径按面板索引记录，文档副本的层 ID 可能不同。
function readSelection(splitGroups, editableStyles, fullCanvas) {
    var doc = documentSnapshot(), s = stringIDToTypeID, selected = {};
    var items = [], files = [], notes = [], effects = [], warnings = [];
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

    function enabledMask(desc, type) {
        var enabled = s(type + "MaskEnabled");
        return flag(desc, type == "user" ? "hasUserMask" : "hasVectorMask") &&
            (!desc.hasKey(enabled) || desc.getBoolean(enabled));
    }

    function inspect(layer, index) {
        var desc = description(layer);
        if (flag(desc, "artboardEnabled")) throw Error("暂不支持画板，请先转换为普通文档。");
        var mode = typeIDToStringID(desc.getEnumerationValue(s("mode")));
        var userMask = enabledMask(desc, "user"), vectorMask = enabledMask(desc, "vector");
        var info = {
            layer: layer, index: index, desc: desc, group: layer.typename == "LayerSet",
            visible: layer.visible, opacity: layer.opacity, clipped: flag(desc, "group"),
            passThrough: mode == "passThrough", mask: userMask || vectorMask,
            blendMode: blendModes[mode] || null
        };
        if (!info.passThrough && mode != "normal" && !info.blendMode)
            info.blendIssue = "无法映射混合模式 " + mode;
        else if (info.blendMode && !editableStyles && activeEffects(desc).length)
            info.blendIssue = "合并样式时需要原背景，请开启“保留可编辑样式”";
        if (desc.getInteger(s("layerKind")) == 2) {
            try {
                if (info.blendIssue) throw Error(info.blendIssue);
                if (vectorMask || activeEffects(desc).length) throw Error("调整层含矢量蒙版或图层样式");
                info.adjustment = readAdjustment(desc);
            } catch (error) { info.skip = error.message; }
        }
        return info;
    }

    function node(name, visible, blendMode) {
        return { name: name, visible: visible, blendMode: blendMode || null, opacity: 100, clipped: false,
            styles: null, children: null, fileIndex: null };
    }

    function png(output, route, mask) {
        output.fileIndex = files.length;
        files.push({ name: output.name, route: route, mask: !!mask });
    }

    function planAdjustment(info, parentPath) {
        var layer = info.layer, adjustment = info.adjustment;
        var output = node(layer.name, info.visible, info.blendMode);
        output.adjustment = adjustment;
        output.opacity = info.opacity;
        if (!adjustment.values) {
            adjustment.id = layer.id;
            effects.push({ id: layer.id, kind: adjustment.kind });
        }
        if (info.mask && !(doc.selectedIds.length == 1 && doc.selectedIds[0] == layer.id && whiteMask(doc)))
            png(output, parentPath.concat({ index: info.index }), true);
        notes.push("“" + layer.name + "”计划在 AE 中重建调整层 · " + adjustment.label);
        return output;
    }

    // 图层混合使用 AE 的 BlendingMode 枚举，与图层样式的下拉序号无关。
    var blendModes = {
        dissolve: "DISSOLVE",
        darken: "DARKEN", multiply: "MULTIPLY", colorBurn: "COLOR_BURN", linearBurn: "LINEAR_BURN", darkerColor: "DARKER_COLOR",
        lighten: "LIGHTEN", screen: "SCREEN", colorDodge: "COLOR_DODGE", linearDodge: "LINEAR_DODGE", lighterColor: "LIGHTER_COLOR",
        overlay: "OVERLAY", softLight: "SOFT_LIGHT", hardLight: "HARD_LIGHT", vividLight: "VIVID_LIGHT",
        linearLight: "LINEAR_LIGHT", pinLight: "PIN_LIGHT", hardMix: "HARD_MIX", difference: "DIFFERENCE",
        exclusion: "EXCLUSION", blendSubtraction: "SUBTRACT", blendDivide: "DIVIDE",
        hue: "HUE", saturation: "SATURATION", color: "COLOR", luminosity: "LUMINOSITY"
    };

    // 只折叠需要读取下层的穿透子组。组蒙版、样式或剪贴会改变合成边界。
    function inspectChildren(info) {
        var layers = info.layer.layers, below = false;
        info.children = [];
        for (var i = layers.length - 1; i >= 0; i--) {
            var child = inspect(layers[i], i);
            info.children[i] = child;
            if (child.group && child.passThrough) inspectChildren(child);
            if (child.clipped || child.skip) continue;
            if (child.adjustment) {
                if (child.visible) info.affectsBelow = true;
                continue;
            }
            if (child.blendIssue) info.mergeReason = "“" + child.layer.name + "”" + child.blendIssue;
            if (child.affectsBelow) {
                var clipBase = i > 0 && flag(description(layers[i - 1]), "group");
                if (child.mergeReason || child.blockedBy || clipBase || child.mask || child.opacity != 100 || activeEffects(child.desc).length) {
                    // 更外层的穿透组也可能有背景，不能在这一层丢掉限制。
                    if (child.visible) {
                        info.blockedBy = child.blockedBy || child.layer.name;
                        if (below) info.mergeReason = "“" + info.blockedBy + "”无法独立穿透到下方图层";
                    }
                } else child.collapse = true;
            }
            if (child.visible) {
                if (child.blendMode || child.blendIssue || child.affectsBelow) info.affectsBelow = true;
                below = true;
            }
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
        if (info.skip) {
            warnings.push("“" + info.layer.name + "”已跳过（" + info.skip + "）");
            return null;
        }
        if (info.adjustment) return planAdjustment(info, parentPath);
        var layer = info.layer, output = node(layer.name, top || info.visible, info.blendMode);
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
                reason = info.mergeReason || "";
            }
        }
        if (reason) notes.push("“" + output.name + "”由 PS 合成（" + reason + "）");
        var split = info.group && splitGroups && !reason;
        if (info.blendMode) {
            step.resetBlend = true;
            if (!info.group && !output.styles && layer.fillOpacity != 100)
                warnings.push("“" + output.name + "”的填充已渲染到 PNG，请核对 AE 中的混合效果");
        }
        if (info.opacity != 100 && (output.styles || split || info.blendMode || info.clipped)) {
            output.opacity = info.opacity;
            step.resetOpacity = true;
        }
        if (split) {
            if (info.collapse) {
                output.collapse = true;
                notes.push("“" + output.name + "”在 AE 中开启折叠变换，保留穿透效果");
            }
            output.children = planChildren(info, route);
            if (!output.children.length) return null;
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
        if (output.styles && output.styles.gradients) effects.push(output.styles.gradients);
        return output;
    }

    function canSeparateClip(chain, first, base) {
        for (var i = first; i <= base; i++) {
            var info = chain[i];
            if ((info.adjustment || info.skip) && info.clipped) continue;
            if (info.adjustment || info.blendIssue || (info.clipped && (info.group || info.layer.allLocked))) return false;
            if (i == base && (info.opacity != 100 || info.blendMode)) return false;
            if (!editableStyles && activeEffects(info.desc).length) return false;
        }
        return true;
    }

    function planChildren(group, route) {
        var children = group.children, result = [];
        for (var first = 0; first < children.length;) {
            var base = first;
            while (base < children.length && children[base].clipped) base++;
            if (base == children.length) throw Error("剪贴图层缺少基底，请先在 Photoshop 中整理该组。");
            if (base == first || !canSeparateClip(children, first, base)) {
                if (base != first && (children[base].adjustment || children[base].skip))
                    throw Error("“" + children[base].layer.name + "”是剪贴基底，请先在 PS 中整理该组。");
                var baseNode = plan(children[base], route, false, base - first);
                if (baseNode) result.push(baseNode);
            } else {
                // 折叠变换会让最下方的剪贴链也读到父组背景。
                var target = result;
                if (base + 1 < children.length || group.collapse) {
                    var clip = node(children[base].layer.name + " · 剪贴", true);
                    result.push(clip);
                    target = clip.children = [];
                }
                for (var j = first; j <= base; j++) {
                    var part = plan(children[j], route, false, 0);
                    if (part) target.push(part);
                }
            }
            first = base + 1;
        }
        return result;
    }

    function standalone(layers, index, ancestorStep) {
        var info = inspect(layers[index], index), layer = info.layer;
        var help = "。请改选包含相关内容的完整组，或先在 Photoshop 副本中合并。";
        if (info.clipped)
            throw Error("“" + layer.name + "”依赖下方图层" + help);
        if (info.blendIssue && !info.skip) throw Error("“" + layer.name + "”" + info.blendIssue + help);
        if (ancestorStep) {
            var active = activeEffects(info.desc);
            if (info.opacity != 100 || info.mask || (active.length && !editableStyles))
                throw Error("上级组“" + layer.name + "”包含透明度、蒙版或样式" + help);
            if (info.blendMode) {
                ancestorStep.resetBlend = true;
                warnings.push("未选择上级组“" + layer.name + "”，已忽略该组自身的混合模式");
            }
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
    var adjustmentStart = -1, adjustmentParent;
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
            var info = standalone(layers, n), first = files.length;
            var item = plan(info, path, true, 0);
            if (!item) continue;
            if (info.group) {
                // 调整层的蒙版也会导出 PNG，但不能用作预合成的底图。
                while (first < files.length && files[first].mask) first++;
                if (first == files.length)
                    warnings.push("“" + item.name + "”仅含调整层，预合成内没有底图。请改选包含下方素材的父组");
                else if (info.passThrough && info.affectsBelow && remaining)
                    warnings.push("“" + item.name + "”的穿透效果仅在组内生效。要保留跨组效果，请选择共同父组");
                else if (info.passThrough && info.affectsBelow && !info.mergeReason)
                    notes.push("“" + item.name + "”是 PS 穿透组，AE 外层显示“正常”，各图层在组内混合。");
            }
            if (item.adjustment && adjustmentStart < 0) {
                adjustmentStart = items.length;
                adjustmentParent = parent;
            }
            if (adjustmentStart >= 0 && parent !== adjustmentParent)
                throw Error("调整层与下方选择不在同一组。请改选包含相关图层的完整组。");
            items.push(item);
        }
    }
    visit(app.activeDocument, []);
    if (!items.length) throw Error(warnings[0] || "没有可导入的图层，请重新选择。");
    if (adjustmentStart >= 0) {
        // AE 调整层会作用于合成内所有下层。只让它影响用户本次选择的内容。
        var last = items.length - 1;
        while (last >= adjustmentStart && items[last].adjustment) {
            items[last].visible = false;
            warnings.push("“" + items[last].name + "”未选中下方内容，导入后默认关闭，请在 AE 中定位后开启");
            last--;
        }
        if (last >= adjustmentStart) {
            var scoped = node(items[adjustmentStart].name + " · 调整范围", true);
            scoped.children = items.splice(adjustmentStart, last - adjustmentStart + 1, scoped);
            notes.push("调整层与所选下方内容放入同一预合成，不影响 AE 原有图层。");
        }
    }
    if (effects.length) notes.push("复杂参数共用一份临时 PSD，解除引用后清理。");
    return { document: doc, items: items, files: files, notes: notes, effects: effects, warnings: warnings };
}

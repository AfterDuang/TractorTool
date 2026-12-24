var styleNames = {
    dropShadow: "投影", innerShadow: "内阴影", outerGlow: "外发光", innerGlow: "内发光",
    bevelEmboss: "斜面和浮雕", chromeFX: "光泽", solidFill: "颜色叠加", gradientFill: "渐变叠加",
    frameFX: "描边", patternFill: "图案叠加"
};

// PS 的默认线性预设也可能带曲线点。明确的曲线优先于显示名和本地化资源名。
function isLinearContour(shape) {
    var c = charIDToTypeID;
    if (shape.hasKey(c("Crv "))) {
        var points = shape.getList(c("Crv "));
        if (points.count) {
            for (var i = 0; i < points.count; i++) {
                var point = points.getObjectValue(i);
                var x = point.getDouble(c("Hrzn")), y = point.getDouble(c("Vrtc"));
                if (x != y || (i == 0 && x != 0) || (i == points.count - 1 && x != 255)) return false;
            }
            return true;
        }
    }
    var name = shape.hasKey(c("Nm  ")) ? shape.getString(c("Nm  ")) : "";
    return /^(线性|Linear)$/i.test(name) || /^\$\$\$\/.*\/Linear(?:=|$)/i.test(name);
}

function effectKeys(active) {
    var keys = [], seen = {};
    for (var i = 0; i < active.length; i++) {
        var key = active[i].key;
        if (!seen.hasOwnProperty(key)) keys.push(key);
        seen[key] = true;
    }
    return keys;
}

function mapStyles(info, active, warnings) {
    var id = stringIDToTypeID, styles = {}, labels = [], seen = {};
    function warn(message) {
        warnings.push("“" + info.layer.name + "” · " + message);
    }
    // AE 下拉框从 1 开始，分隔线也占用序号。
    var modes = {
        normal: 1, dissolve: 2, darken: 4, multiply: 5, colorBurn: 6, linearBurn: 7, darkerColor: 8,
        lighten: 10, screen: 11, colorDodge: 12, linearDodge: 13, lighterColor: 14, overlay: 16,
        softLight: 17, hardLight: 18, vividLight: 19, linearLight: 20, pinLight: 21, hardMix: 22,
        difference: 24, exclusion: 25, hue: 27, saturation: 28, color: 29, luminosity: 30
    };

    function flag(source, name) {
        return source.hasKey(id(name)) && source.getBoolean(id(name));
    }

    function number(source, name) {
        var key = id(name), type = source.getType(key);
        if (type == DescValueType.UNITDOUBLE) return source.getUnitDoubleValue(key);
        if (type == DescValueType.INTEGERTYPE) return source.getInteger(key);
        return source.getDouble(key);
    }

    function choice(source, name, options) {
        var value = typeIDToStringID(source.getEnumerationValue(id(name)));
        if (options.hasOwnProperty(value)) return options[value];
        warn(label + "的选项 " + value + " 无法对应，使用 AE 的第一项");
        return 1;
    }

    function color(source, name) {
        var rgb = source.getObjectValue(id(name));
        if (!rgb.hasKey(id("red"))) throw Error("图层样式仅支持 RGB 颜色。");
        // Photoshop 的 Grn 通道在部分版本中解析为 grain。
        var green = rgb.hasKey(id("grain")) ? "grain" : "green";
        return [number(rgb, "red") / 255, number(rgb, green) / 255, number(rgb, "blue") / 255, 1];
    }

    function bevel(fx) {
        if (flag(fx, "useShape") || flag(fx, "useTexture")) warn("斜面和浮雕已忽略附加等高线或纹理");
        return {
            bevelStyle: choice(fx, "bevelStyle", { outerBevel: 1, innerBevel: 2, emboss: 3, pillowEmboss: 4, strokeEmboss: 5 }),
            bevelTechnique: choice(fx, "bevelTechnique", { softMatte: 1, preciseMatte: 2, slopeLimitMatte: 3 }),
            strengthRatio: number(fx, "strengthRatio"),
            bevelDirection: choice(fx, "bevelDirection", { "in": 1, out: 2 }),
            blur: number(fx, "blur"), softness: number(fx, "softness"),
            localLightingAngle: number(fx, "localLightingAngle"), localLightingAltitude: number(fx, "localLightingAltitude"),
            highlightMode: choice(fx, "highlightMode", modes), highlightColor: color(fx, "highlightColor"),
            highlightOpacity: number(fx, "highlightOpacity"),
            shadowMode: choice(fx, "shadowMode", modes), shadowColor: color(fx, "shadowColor"),
            shadowOpacity: number(fx, "shadowOpacity"), useGlobalAngle: flag(fx, "useGlobalAngle") ? 1 : 0
        };
    }

    function mapOne(name, fx) {
        if (name == "patternFill" || !styleNames.hasOwnProperty(name)) throw Error("没有可用的对应样式");
        var gradientGlow = (name == "outerGlow" || name == "innerGlow") && fx.hasKey(id("gradient"));
        var contour = id(name == "chromeFX" ? "mappingShape" : "transferSpec");
        if (fx.hasKey(contour)) {
            var linear = false;
            try { linear = isLinearContour(fx.getObjectValue(contour)); }
            catch (_) { /* 无法识别的曲线也保留样式本身。 */ }
            if (!linear) warn(label + (gradientGlow ? "使用渐变，请核对导入后的等高线" : "的等高线无法原样迁移，改用 AE 默认曲线"));
        }
        // 带色标的效果由 PSD 传递，直接写参数会丢失颜色和透明度节点。
        if (name == "gradientFill" || gradientGlow) {
            if (!fx.hasKey(id("gradient"))) throw Error("缺少渐变信息");
            var gradient = fx.getObjectValue(id("gradient"));
            if (gradient.hasKey(id("gradientForm")) &&
                typeIDToStringID(gradient.getEnumerationValue(id("gradientForm"))) != "customStops")
                throw Error("非色标渐变");
            return null;
        }
        if (name == "bevelEmboss") return bevel(fx);
        if (name == "frameFX" && typeIDToStringID(fx.getEnumerationValue(id("paintType"))) != "solidColor")
            throw Error("非纯色描边");

        var params = { mode2: choice(fx, "mode", modes), color: color(fx, "color"), opacity: number(fx, "opacity") };
        if (name == "solidFill") return params;
        if (name == "frameFX") {
            if (flag(fx, "overprint")) warn("描边已忽略叠印选项");
            params.size = number(fx, "size");
            params.style = choice(fx, "style", { outsetFrame: 1, insetFrame: 2, centeredFrame: 3 });
            return params;
        }

        params.blur = number(fx, "blur");
        if (name == "chromeFX") {
            params.localLightingAngle = number(fx, "localLightingAngle");
            params.distance = number(fx, "distance");
            params.invert = flag(fx, "invert") ? 1 : 0;
            return params;
        }
        params.chokeMatte = number(fx, "chokeMatte");
        params.noise = number(fx, "noise");
        if (name == "dropShadow" || name == "innerShadow") {
            params.useGlobalAngle = flag(fx, "useGlobalAngle") ? 1 : 0;
            params.localLightingAngle = number(fx, "localLightingAngle");
            params.distance = number(fx, "distance");
            if (name == "dropShadow") params.layerConceals = flag(fx, "layerConceals") ? 1 : 0;
        } else {
            params.AEColorChoice = 1;
            params.glowTechnique = choice(fx, "glowTechnique", { softMatte: 1, preciseMatte: 2 });
            params.inputRange = number(fx, "inputRange");
            params.shadingNoise = number(fx, "shadingNoise");
            if (name == "innerGlow") params.innerGlowSource = choice(fx, "innerGlowSource", { edgeGlow: 1, centerGlow: 2 });
        }
        return params;
    }

    // 每个样式独立处理。AE 每种样式只能保留一个实例。
    for (var i = 0; i < active.length; i++) {
        var item = active[i], name = item.name, label = styleNames[name] || name;
        if (seen.hasOwnProperty(name)) {
            if (seen[name] == 1) warn(label + "只保留首个可迁移实例，后续实例已忽略");
            seen[name]++;
            continue;
        }
        try {
            var values = mapOne(name, item.fx);
            if (values) styles[name] = values;
            else {
                if (!styles.gradients) styles.gradients = { id: info.layer.id, effects: [] };
                styles.gradients.effects.push({ name: name, index: i, label: label });
            }
            seen[name] = 1;
            labels.push(label);
        } catch (error) {
            warn(label + "已忽略（" + error.message + "）");
        }
    }
    if (!labels.length) return null;
    if (styles.bevelEmboss && styles.bevelEmboss.bevelStyle == 5 && !styles.frameFX) {
        styles.bevelEmboss.bevelStyle = 2;
        warn("描边浮雕缺少对应描边，改用内斜面");
    }

    var effects = info.desc.getObjectValue(id("layerEffects"));
    if (effects.hasKey(id("scale")) && number(effects, "scale") != 100)
        warn("按 PS 提供的像素参数迁移，请核对样式缩放");

    for (var key in styles) {
        if (!styles.hasOwnProperty(key) || !styles[key].useGlobalAngle) continue;
        try {
            var light = new ActionReference();
            light.putProperty(id("property"), id("globalAngle"));
            light.putEnumerated(id("document"), id("ordinal"), id("targetEnum"));
            styles.globalAngle = number(executeActionGet(light), "globalAngle");
            // 斜面的局部高度不是文档全局光的高度。
            if (styles.bevelEmboss && styles.bevelEmboss.useGlobalAngle)
                warn("斜面和浮雕使用全局光，请在 AE 中核对光照高度");
        } catch (_) {
            warn("未能读取 PS 全局光，请在 AE 中核对光照角度");
        }
        break;
    }
    return { values: styles, labels: labels };
}

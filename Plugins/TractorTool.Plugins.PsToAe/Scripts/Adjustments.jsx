// 只接受 AE 有直接对应效果的 PS 调整。简单数值直接传递，复杂参数交给 Adobe 的分层导入器。
var adjustmentEffects = {
    brightnessEvent: ["亮度/对比度", "ADBE Brightness & Contrast 2"],
    levels: ["色阶", "ADBE Easy Levels"],
    curves: ["曲线", "ADBE CurvesCustom"],
    exposure: ["曝光度", "ADBE Exposure2"],
    vibrance: ["自然饱和度", "ADBE Vibrance"],
    hueSaturation: ["色相/饱和度", "ADBE HUE SATURATION"],
    colorBalance: ["色彩平衡", "ADBE Color Balance 2"],
    blackAndWhite: ["黑白", "ADBE Black&White"],
    photoFilter: ["照片滤镜", "ADBE PhotoFilterPS"],
    channelMixer: ["通道混合器", "ADBE CHANNEL MIXER"],
    selectiveColor: ["可选颜色", "ADBE SelectiveColor"],
    invert: ["反相", "ADBE Invert"],
    posterization: ["色调分离", "ADBE Posterize"],
    thresholdClassEvent: ["阈值", "ADBE Threshold2"]
};

function readAdjustment(desc) {
    var s = stringIDToTypeID, list = desc.getList(s("adjustment"));
    var kind = typeIDToStringID(list.getObjectType(0)), entry = adjustmentEffects[kind];
    if (!entry) throw Error("AE 没有对应的原生调整效果");
    var d = list.getObjectValue(0);
    var plan = { kind: kind, label: entry[0], matchName: entry[1] };
    switch (kind) {
        case "brightnessEvent":
            plan.values = [d.getInteger(s("brightness")), d.getInteger(s("center")), +d.getBoolean(s("useLegacy"))];
            break;
        case "exposure":
            plan.first = 3;
            plan.values = [d.getDouble(s("exposure")), d.getDouble(s("offset")), d.getDouble(s("gammaCorrection"))];
            break;
        case "vibrance":
            if (d.hasKey(s("temperature")) || d.hasKey(s("tint"))) throw Error("暂不支持新版颜色和自然饱和度");
            plan.values = [d.getInteger(s("vibrance")), d.getInteger(s("saturation"))];
            break;
        case "hueSaturation":
            // 分色范围是 AE 自定义控件。绝不能把局部调色写成全局调整。
            if (d.getBoolean(s("colorize"))) break;
            var changes = d.hasKey(s("adjustment")) ? d.getList(s("adjustment")) : null;
            if (!changes || !changes.count) plan.values = [];
            else if (changes.count == 1) {
                var change = changes.getObjectValue(0);
                if (change.count == 3 && change.hasKey(s("hue")) && change.hasKey(s("saturation")) && change.hasKey(s("lightness"))) {
                    plan.first = 4;
                    plan.values = [change.getInteger(s("hue")), change.getInteger(s("saturation")), change.getInteger(s("lightness"))];
                }
            }
            break;
        case "colorBalance":
            var values = [], ranges = ["shadowLevels", "midtoneLevels", "highlightLevels"];
            for (var i = 0; i < ranges.length; i++) {
                var levels = d.getList(s(ranges[i]));
                for (var j = 0; j < 3; j++) values.push(levels.getInteger(j));
            }
            values.push(+d.getBoolean(s("preserveLuminosity")));
            plan.values = values;
            break;
        case "invert":
            plan.values = [];
            break;
        case "posterization":
            plan.values = [d.getInteger(s("levels"))];
            break;
        case "thresholdClassEvent":
            plan.values = [d.getInteger(s("level")) / 255];
            break;
    }
    return plan;
}

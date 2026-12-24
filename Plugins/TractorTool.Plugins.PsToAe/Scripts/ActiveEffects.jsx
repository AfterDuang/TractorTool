// 同一种样式可能以单对象或 Multi 列表出现。只统计实际启用的实例。
function activeEffects(desc) {
    var id = stringIDToTypeID, result = [];
    if (!desc.hasKey(id("layerEffects")) ||
        (desc.hasKey(id("layerFXVisible")) && !desc.getBoolean(id("layerFXVisible")))) return result;

    function collect(key, fx, type) {
        if (!fx.hasKey(id("enabled")) || !fx.getBoolean(id("enabled")) ||
            (fx.hasKey(id("present")) && !fx.getBoolean(id("present")))) return;
        var name = typeIDToStringID(key);
        result.push({ name: name.replace(/Multi$/, ""), key: name, fx: fx, type: type });
    }

    var effects = desc.getObjectValue(id("layerEffects"));
    for (var i = 0; i < effects.count; i++) {
        var key = effects.getKey(i), kind = effects.getType(key);
        if (kind == DescValueType.OBJECTTYPE) {
            collect(key, effects.getObjectValue(key), effects.getObjectType(key));
        } else if (kind == DescValueType.LISTTYPE) {
            var list = effects.getList(key);
            for (var j = 0; j < list.count; j++)
                collect(key, list.getObjectValue(j), list.getObjectType(j));
        }
    }
    return result;
}

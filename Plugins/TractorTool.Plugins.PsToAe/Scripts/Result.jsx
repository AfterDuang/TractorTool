// Photoshop 和 AE 的 ExtendScript 不保证提供 JSON。只编码本插件返回的简单数据。
function pack(value) {
    if (value === null) return "null";
    if (typeof value == "number" || typeof value == "boolean") return String(value);
    if (typeof value == "string") {
        return '"' + value.replace(/["\\\x00-\x1f]/g, function (ch) {
            return "\\u" + ("000" + ch.charCodeAt(0).toString(16)).slice(-4);
        }) + '"';
    }
    var parts = [];
    if (value instanceof Array) {
        for (var i = 0; i < value.length; i++) parts.push(pack(value[i]));
        return "[" + parts.join(",") + "]";
    }
    for (var key in value) {
        if (value.hasOwnProperty(key)) parts.push(pack(key) + ":" + pack(value[key]));
    }
    return "{" + parts.join(",") + "}";
}

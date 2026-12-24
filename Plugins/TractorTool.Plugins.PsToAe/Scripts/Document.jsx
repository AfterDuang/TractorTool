function documentSnapshot() {
    if (!app.documents.length) throw Error("请在 Photoshop 中打开文档并选择图层。");
    var doc = app.activeDocument, s = stringIDToTypeID;
    if (doc.mode != DocumentMode.RGB || doc.bitsPerChannel != BitsPerChannelType.EIGHT || doc.pixelAspectRatio != 1)
        throw Error("请使用 RGB、8 位、方形像素的 Photoshop 文档。");

    var ref = new ActionReference(), key = s("targetLayersIDs");
    ref.putProperty(s("property"), key);
    ref.putEnumerated(s("document"), s("ordinal"), s("targetEnum"));
    var desc = executeActionGet(ref);
    var ids = desc.hasKey(key) ? desc.getList(key) : null;
    var selected = [], count = ids ? ids.count : 0;
    if (!count) throw Error("请在 Photoshop 中选择一个或多个图层或组。");
    for (var i = 0; i < count; i++) selected.push(ids.getReference(i).getIdentifier());

    var state = new ActionReference();
    state.putProperty(s("historyState"), s("currentHistoryState"));
    return {
        documentId: doc.id, documentName: doc.name,
        width: Math.round(doc.width.as("px")), height: Math.round(doc.height.as("px")),
        historyId: executeActionGet(state).getInteger(s("ID")), selectedIds: selected
    };
}

function describe(layerId, property) {
    var ref = new ActionReference(), s = stringIDToTypeID;
    if (property) ref.putProperty(s("property"), s(property));
    ref.putIdentifier(s("layer"), layerId);
    return executeActionGet(ref);
}

// Photoshop 的蒙版直方图只对应当前活动层。只在确认整幅画布全白时省去蒙版素材。
function whiteMask(doc) {
    var s = stringIDToTypeID, channel = new ActionReference();
    channel.putProperty(s("property"), s("histogram"));
    channel.putEnumerated(s("channel"), s("channel"), s("mask"));
    return executeActionGet(channel).getList(s("histogram")).getInteger(255) == doc.width * doc.height;
}

function checkDocument(expected) {
    var now = documentSnapshot();
    if (expected.documentId != now.documentId || expected.documentName != now.documentName ||
        expected.historyId != now.historyId || expected.width != now.width || expected.height != now.height ||
        expected.selectedIds.join(",") != now.selectedIds.join(","))
        throw Error("Photoshop 文档或所选图层已更改，请重新读取后再导入。");
    return true;
}

function setLayerEffects(layer, effects) {
    var s = stringIDToTypeID, request = new ActionDescriptor(), ref = new ActionReference();
    ref.putProperty(s("property"), s("layerEffects"));
    ref.putIdentifier(s("layer"), layer.id);
    request.putReference(s("null"), ref);
    request.putObject(s("to"), s("layerEffects"), effects);
    executeAction(s("set"), request, DialogModes.NO);
}

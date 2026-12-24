function readTarget() {
    var project = app.project, comp = project.activeItem;
    if (!project.file || !project.file.exists) throw Error("请先在 After Effects 中保存工程。");
    if (!(comp instanceof CompItem)) throw Error("请在 After Effects 中打开目标合成并点一下时间线。");
    if (comp.pixelAspect != 1) throw Error("请使用方形像素的 AE 合成，以便原位放置图层。");
    return { projectPath: project.file.fsName, compId: comp.id, name: comp.name,
        width: comp.width, height: comp.height, application: BridgeTalk.appSpecifier };
}

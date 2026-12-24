// 只连接已运行的 AE。超时不能认定对方没有提交，更不能自动重发。
function sendToAe(script, timeout) {
    var message = new BridgeTalk();
    var targets = BridgeTalk.getTargets(-999), running = null;
    for (var i = 0; i < targets.length; i++) {
        var target = targets[i];
        if (target.indexOf("aftereffects-") != 0 || !BridgeTalk.isRunning(target)) continue;
        if (running && target != running) return "ERR:检测到多个 AE 版本正在运行，请只保留目标版本。";
        running = target;
    }
    if (!running)
        return "ERR:请先打开 After Effects，在已保存的工程中打开目标合成。";
    message.target = running;
    message.timeout = timeout;
    var result = "ERR:AE 未在时限内返回结果。请先核对合成和素材，再决定是否重试。";
    message.body = "encodeURIComponent(eval(decodeURIComponent(\"" + encodeURIComponent(script) + "\")))";
    message.onResult = function (reply) { result = decodeURIComponent(reply.body); };
    // BridgeTalk 的底层错误可能回显整段脚本。业务错误由 onResult 原样传回。
    message.onError = function () { result = "ERR:AE 脚本通信失败，请检查当前合成和已导入素材后再重试。"; };
    message.send(timeout);
    return result;
}

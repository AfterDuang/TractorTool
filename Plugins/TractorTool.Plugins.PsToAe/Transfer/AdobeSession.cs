using System.Runtime.InteropServices;
using System.Text.Json;

namespace TractorTool.Plugins.PsToAe.Transfer;

internal sealed class AdobeSession(object photoshop)
{
    private static readonly string Result = Read("Result");
    private static readonly string Document = Read("Document");
    private static readonly string Effects = Read("ActiveEffects");
    private static readonly string SelectionScript = Document + Effects + Read("Styles") + Read("Adjustments") + Read("Selection");
    private static readonly string PngScript = Document + Read("Photoshop");
    private static readonly string EffectDocument = Document + Effects + Read("EffectDocument");
    private static readonly string TargetScript = Read("Target");
    private static readonly string ImportScript = TargetScript + Read("AfterEffects");
    private static readonly string EffectLayers = Read("EffectLayers");
    private static readonly string Bridge = Read("Bridge");

    // COM 指针只在创建它的 STA 线程使用。只附着已打开的 PS，不启动或退出用户的软件。
    public static Task<T> RunAsync<T>(Func<AdobeSession, T> work, CancellationToken token)
    {
        var result = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try
            {
                token.ThrowIfCancellationRequested();
                var type = Type.GetTypeFromProgID("Photoshop.Application");
                if (type is null || GetActiveObject(type.GUID, 0, out var app) < 0)
                    throw new InvalidOperationException("未连接到 Photoshop。请打开 PS 文档，并确认两个程序的运行权限相同。");
                T value;
                try { value = work(new AdobeSession(app)); }
                finally { Marshal.ReleaseComObject(app); }
                result.SetResult(value);
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { result.SetCanceled(token); }
            catch (Exception ex) { result.SetException(ex); }
        }) { IsBackground = true, Name = "PsToAe" };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return result.Task;
    }

    public Selection ReadSelection(bool splitGroups, bool editableStyles, bool fullCanvas) =>
        Execute<Selection>(Wrap(SelectionScript, $"readSelection({Json(splitGroups)},{Json(editableStyles)},{Json(fullCanvas)})"));

    public Composition ReadTarget() => InAfterEffects<Composition>(TargetScript, "readTarget()", 15);

    public void CheckDocument(string snapshot) =>
        Execute<bool>(Wrap(Document, $"checkDocument({snapshot})"));

    public ExportedPng ExportLayer(string snapshot, PngExport item, string path, bool fullCanvas, bool batch, int? copyId) =>
        Execute<ExportedPng>(Wrap(PngScript,
            $"exportLayer({snapshot},{Json(item)},{Json(path)},{Json(fullCanvas)},{Json(batch)},{Json(copyId)})"));

    public void CloseExportBatch(string snapshot, int copyId, bool complete) =>
        Execute<bool>(Wrap(PngScript, $"closeExportBatch({snapshot},{copyId},{Json(complete)})"));

    public string ExportEffectDocument(string snapshot, JsonElement[] effects, string path, bool fullCanvas) =>
        Execute<string>(Wrap(EffectDocument, $"exportEffectDocument({snapshot},{Json(effects)},{Json(path)},{Json(fullCanvas)})"));

    public ImportResult ImportLayers(Composition target, Selection source, List<PngAsset?> files, string folderName,
        string? effectPath, string effectError)
    {
        var tree = Json(new { source.Document.Width, source.Document.Height, source.Items, effectError });
        var call = $"importLayers({Json(target)},{tree},{Json(files)},{Json(folderName)},{Json(effectPath)})";
        return InAfterEffects<ImportResult>(effectPath == null ? ImportScript : ImportScript + EffectLayers, call, 120);
    }

    private T InAfterEffects<T>(string body, string call, int timeout)
    {
        var script = JsonSerializer.Serialize(Wrap(body, call));
        return Execute<T>($"(function(){{\n{Bridge}\nreturn sendToAe({script},{timeout});}})();");
    }

    public static string Json<T>(T value) => JsonSerializer.Serialize(value, JsonSerializerOptions.Web);

    private static string Wrap(string script, string call) => $$"""
        (function(){
        {{Result}}
        {{script}}
        try { return "OK:" + pack({{call}}); }
        catch (e) { return "ERR:" + (e.message || e.toString()); }
        })()
        """;

    private T Execute<T>(string script)
    {
        string? reply;
        try { reply = ((dynamic)photoshop).DoJavaScript(script); }
        catch (COMException ex)
        {
            throw new InvalidOperationException(
                $"Photoshop 脚本通信失败（0x{ex.HResult:X8}）。请先结束弹窗或当前编辑，并检查两端状态。");
        }
        if (reply?.StartsWith("ERR:", StringComparison.Ordinal) == true)
            throw new InvalidOperationException(reply[4..]);
        if (reply?.StartsWith("OK:", StringComparison.Ordinal) != true)
            throw new InvalidDataException("Adobe 未返回有效结果。请先核对合成再重试。");
        return JsonSerializer.Deserialize<T>(reply.AsSpan(3), JsonSerializerOptions.Web)
            ?? throw new InvalidDataException("Adobe 未返回有效数据。");
    }

    private static string Read(string name)
    {
        using var stream = typeof(AdobeSession).Assembly.GetManifestResourceStream(name + ".jsx")
            ?? throw new InvalidDataException($"缺少 {name} 脚本，请重新安装插件。");
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd() + "\n";
    }

    [DllImport("oleaut32.dll")]
    private static extern int GetActiveObject(in Guid clsid, nint reserved,
        [MarshalAs(UnmanagedType.IUnknown)] out object instance);
}

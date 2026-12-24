using System.Text.Json;
using TractorTool.Contracts.Tasks;

namespace TractorTool.Plugins.PsToAe.Transfer;

internal sealed record SourceDocument(int DocumentId, string DocumentName, int Width, int Height, int HistoryId, int[] SelectedIds);

internal sealed record SourceLayer(string Name, bool Visible, double Opacity, bool Clipped, string? BlendMode, bool Collapse,
    JsonElement? Styles, JsonElement? Adjustment, SourceLayer[]? Children, int? FileIndex);

// 文件索引与 PS 导出计划一一对应。全白蒙版不落盘，保留空槽以免后续图层错位。
internal sealed record PngExport(string Name, JsonElement Route, bool Mask);
internal sealed record PngBounds(int Left, int Top, int Width, int Height);
internal sealed record ExportedPng(PngBounds? Bounds, int? CopyId);
internal sealed record PngAsset(string Path, PngBounds Bounds);

internal sealed record Selection(SourceDocument Document, SourceLayer[] Items, PngExport[] Files,
    string[] Notes, JsonElement[] Effects, string[] Warnings);

internal sealed record Composition(string ProjectPath, int CompId, string Name, int Width, int Height, string Application);

internal sealed record ImportResult(int Count, int Skipped, string? Error, string[] Warnings);

internal sealed record LayerTransfer(Selection Source, Composition Target, bool FullCanvas)
{
    private const string FolderName = "TractorTool";

    private string OutputDirectory { get; } = Path.Combine(
        Path.GetDirectoryName(Target.ProjectPath) ?? throw new InvalidDataException("无法定位 AE 工程目录。"), FolderName);

    public static Task<LayerTransfer> InspectAsync(bool splitGroups, bool editableStyles, bool fullCanvas, CancellationToken token) =>
        AdobeSession.RunAsync(session =>
        {
            var selection = session.ReadSelection(splitGroups, editableStyles, fullCanvas);
            token.ThrowIfCancellationRequested();
            return new LayerTransfer(selection, session.ReadTarget(), fullCanvas);
        }, token);

    public Task<(string Summary, string[] Warnings)> ImportAsync(Action<BackgroundTaskProgress, string?> report, CancellationToken token) =>
        AdobeSession.RunAsync(session =>
        {
            var effectPath = Source.Effects.Length == 0 ? null
                : Path.Combine(Path.GetTempPath(), $"TractorTool-PsToAe-{Guid.NewGuid():N}.psd");
            var (files, effectError) = ExportFiles(session, effectPath, update => report(update, null), token);
            var sentEffect = effectError.Length == 0 ? effectPath : null;

            // 从发送起，超时或取消都不能证明 AE 没有引用素材。
            var pngCount = files.Count(file => file != null);
            report(new(90, "正在写入 AE 合成，请勿切换工程…"), pngCount > 0 ? OutputDirectory : "");
            ImportResult result;
            try { result = session.ImportLayers(Target, Source, files, FolderName, sentEffect, effectError); }
            catch (Exception ex) when (effectPath != null)
            {
                if (sentEffect != null)
                    throw new InvalidOperationException($"{ex.Message} 未确认 AE 已解除引用，已保留临时文件 {effectPath}");
                if (!TryDelete(effectPath))
                    throw new IOException($"{ex.Message} 临时效果文件未能删除，可稍后清理 {effectPath}");
                throw;
            }
            var cleanup = effectPath != null && !TryDelete(effectPath)
                ? $" 临时效果文件未能删除，可稍后清理 {effectPath}" : "";
            if (result.Error != null)
            {
                var detail = result.Warnings.Length == 0 ? "" : $" 写入期间有 {result.Warnings.Length} 条提示。{result.Warnings[0]}";
                throw new InvalidOperationException(result.Error + detail + cleanup);
            }
            if (result.Count + result.Skipped != Source.Items.Length)
                throw new InvalidDataException("AE 返回的导入数量不符，请检查当前合成。" + cleanup);
            var warnings = Source.Warnings.Concat(result.Warnings).ToArray();
            var summary = $"已将 {result.Count} 项导入“{Target.Name}”，已导出 {pngCount} 张 PNG。";
            if (warnings.Length != 0) summary += $" 有 {warnings.Length} 条提示。";
            return (summary + cleanup, warnings);
        }, token);

    private (List<PngAsset?> Files, string EffectError) ExportFiles(AdobeSession session, string? effectPath,
        Action<BackgroundTaskProgress> report, CancellationToken token)
    {
        var snapshot = AdobeSession.Json(Source.Document);
        var total = Source.Files.Length;
        // 纯参数调整无需导出素材，也要复核排队期间是否已切换文档或选择。
        if (total == 0 && effectPath == null) session.CheckDocument(snapshot);
        var pngPercent = effectPath == null ? 90.0 : 89.0;
        var files = new List<PngAsset?>(total);
        string? temporary = null;
        if (total > 0) Directory.CreateDirectory(OutputDirectory);
        try
        {
            int? copyId = null;
            var published = 0;
            try
            {
                for (var i = 0; i < total; i++)
                {
                    token.ThrowIfCancellationRequested();
                    var item = Source.Files[i];
                    var action = item.Mask ? "检查蒙版" : "导出图片";
                    report(new(pngPercent * i / total, $"正在{action} {i + 1} / {total} · {item.Name}"));
                    temporary = Path.Combine(OutputDirectory, $"{Guid.NewGuid():N}.png");
                    var png = session.ExportLayer(snapshot, item, temporary, FullCanvas, total > 1, copyId);
                    copyId ??= png.CopyId;
                    if (item.Mask && png.Bounds == null)
                    {
                        files.Add(null);
                        temporary = null;
                        continue;
                    }
                    if (png.Bounds is not { Width: > 0, Height: > 0 } || new FileInfo(temporary).Length == 0)
                        throw new InvalidDataException($"Photoshop 未能导出“{item.Name}”。");
                    var name = item.Mask ? item.Name + " · 蒙版" : item.Name;
                    files.Add(new(PublishPng(temporary, ++published, name, token), png.Bounds));
                    temporary = null;
                }
            }
            finally
            {
                if (copyId is int id) session.CloseExportBatch(snapshot, id, files.Count == total);
            }
            var effectError = "";
            if (effectPath != null)
            {
                token.ThrowIfCancellationRequested();
                report(new(pngPercent, "正在传递原生效果参数…"));
                effectError = session.ExportEffectDocument(snapshot, Source.Effects, effectPath, FullCanvas);
            }
            token.ThrowIfCancellationRequested();
            return (files, effectError);
        }
        catch (Exception error)
        {
            // 目录可能由多个工程共用，只撤回本次尚未交给 AE 的文件。
            var remaining = new List<string>();
            foreach (var path in files.Select(file => file?.Path).Append(temporary).Append(effectPath))
                if (path != null && !TryDelete(path)) remaining.Add(path);
            // 任务列表展示最内层异常，清理结果与原始原因需在同一条消息中。
            if (remaining.Count > 0)
                throw new IOException($"{error.Message} 以下文件未能清理，请检查 {string.Join("、", remaining)}");
            throw;
        }
    }

    private static bool TryDelete(string path)
    {
        try { File.Delete(path); return true; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
    }

    private string PublishPng(string temporary, int index, string name, CancellationToken token)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var safe = new string(name.Take(64).Select(c => invalid.Contains(c) || c == '%' ? '_' : c).ToArray());
        if (safe.Length != 0 && char.IsHighSurrogate(safe[^1])) safe = safe[..^1];
        var stem = $"{index:D3}-{safe}";

        // 同目录更名时禁止覆盖，其他工程刚占用该名字也能安全顺延。
        for (var number = 1; ; number++)
        {
            token.ThrowIfCancellationRequested();
            var suffix = number == 1 ? "" : $" ({number})";
            var path = Path.Combine(OutputDirectory, $"{stem}{suffix}.png");
            if (Path.Exists(path)) continue;
            try { File.Move(temporary, path, overwrite: false); return path; }
            catch (IOException) when (Path.Exists(path)) { }
        }
    }
}

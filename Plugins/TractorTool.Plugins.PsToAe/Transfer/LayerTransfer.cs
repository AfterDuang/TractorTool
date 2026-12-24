using System.Text.Json;
using TractorTool.Contracts.Tasks;

namespace TractorTool.Plugins.PsToAe.Transfer;

internal sealed record SourceDocument(int DocumentId, string DocumentName, int Width, int Height, int HistoryId, int[] SelectedIds);

internal sealed record SourceLayer(string Name, bool Visible, double Opacity, bool Clipped,
    JsonElement? Styles, SourceLayer[]? Children, int? FileIndex);

// Route 只由 PS 生成和解释。AE 通过 FileIndex 引用实际落盘的 PNG。
internal sealed record PngExport(string Name, JsonElement Route);
internal sealed record PngBounds(int Left, int Top, int Width, int Height);
internal sealed record ExportedPng(PngBounds Bounds, int? CopyId);
internal sealed record PngAsset(string Path, PngBounds Bounds);

internal sealed record Selection(SourceDocument Document, SourceLayer[] Items, PngExport[] Files,
    string[] Notes, JsonElement[] Gradients, string[] Warnings);

internal sealed record Composition(string ProjectPath, int CompId, string Name, int Width, int Height, string Application);

internal sealed record ImportResult(int Count, string? Error, string[] Warnings);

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
            var gradientPath = Source.Gradients.Length == 0 ? null
                : Path.Combine(Path.GetTempPath(), $"TractorTool-PsToAe-{Guid.NewGuid():N}.psd");
            var (files, gradientError) = ExportFiles(session, gradientPath, update => report(update, null), token);
            var sentGradient = gradientError.Length == 0 ? gradientPath : null;

            // 从发送起，超时或取消都不能证明 AE 没有引用素材。
            report(new(90, "正在写入 AE 合成，请勿切换工程…"), OutputDirectory);
            ImportResult result;
            try { result = session.ImportLayers(Target, Source, files, FolderName, sentGradient, gradientError); }
            catch (Exception ex) when (gradientPath != null)
            {
                if (sentGradient != null)
                    throw new InvalidOperationException($"{ex.Message} 未确认 AE 已解除引用，已保留临时文件 {gradientPath}");
                if (!TryDelete(gradientPath))
                    throw new IOException($"{ex.Message} 临时渐变文件未能删除，可稍后清理 {gradientPath}");
                throw;
            }
            var cleanup = gradientPath != null && !TryDelete(gradientPath)
                ? $" 临时渐变文件未能删除，可稍后清理 {gradientPath}" : "";
            if (result.Error != null)
            {
                var detail = result.Warnings.Length == 0 ? "" : $" 写入期间有 {result.Warnings.Length} 条提示。{result.Warnings[0]}";
                throw new InvalidOperationException(result.Error + detail + cleanup);
            }
            if (result.Count != Source.Items.Length)
                throw new InvalidDataException("AE 返回的导入数量不符，请检查当前合成。" + cleanup);
            var warnings = Source.Warnings.Concat(result.Warnings).ToArray();
            var summary = $"已将 {result.Count} 项导入“{Target.Name}”，共 {files.Count} 张 PNG。";
            if (warnings.Length != 0) summary += $" 有 {warnings.Length} 条样式提示。";
            return (summary + cleanup, warnings);
        }, token);

    private (List<PngAsset> Files, string GradientError) ExportFiles(AdobeSession session, string? gradientPath,
        Action<BackgroundTaskProgress> report, CancellationToken token)
    {
        var snapshot = AdobeSession.Json(Source.Document);
        var total = Source.Files.Length;
        var pngPercent = gradientPath == null ? 90.0 : 89.0;
        var files = new List<PngAsset>(total);
        string? temporary = null;
        Directory.CreateDirectory(OutputDirectory);
        try
        {
            int? copyId = null;
            try
            {
                for (var i = 0; i < total; i++)
                {
                    token.ThrowIfCancellationRequested();
                    var item = Source.Files[i];
                    report(new(pngPercent * i / total, $"正在从 PS 导出第 {i + 1} / {total} 张图片 · {item.Name}"));
                    temporary = Path.Combine(OutputDirectory, $"{Guid.NewGuid():N}.png");
                    var png = session.ExportLayer(snapshot, item.Route, temporary, FullCanvas, total > 1, copyId);
                    copyId ??= png.CopyId;
                    if (png.Bounds.Width <= 0 || png.Bounds.Height <= 0 || new FileInfo(temporary).Length == 0)
                        throw new InvalidDataException($"Photoshop 未能导出“{item.Name}”。");
                    files.Add(new(PublishPng(temporary, i + 1, item.Name, token), png.Bounds));
                    temporary = null;
                }
            }
            finally
            {
                if (copyId is int id) session.CloseExportBatch(snapshot, id, files.Count == total);
            }
            var gradientError = "";
            if (gradientPath != null)
            {
                token.ThrowIfCancellationRequested();
                report(new(pngPercent, "正在传递渐变色标…"));
                gradientError = session.ExportGradients(snapshot, Source.Gradients, gradientPath, FullCanvas);
            }
            token.ThrowIfCancellationRequested();
            return (files, gradientError);
        }
        catch (Exception error)
        {
            // 目录可能由多个工程共用，只撤回本次尚未交给 AE 的文件。
            var remaining = new List<string>();
            foreach (var path in files.Select(file => file.Path).Append(temporary).Append(gradientPath))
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

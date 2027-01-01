using System.Text.Json;
using TractorTool.Contracts.Packages;
using TractorTool.Contracts.Processes;

namespace TractorTool.Plugins.AiSubtitle.Processing;

internal sealed record MediaInput(string Path, AudioTrack Track, long DurationMs, string Language);

internal static class Inference
{
    private sealed record Cue(long StartMs, long EndMs, string Text, bool Truncated = false);
    private sealed record Recognition(string Device, Cue[] Segments);
    private sealed record Translation(int Id, string Text);

    internal static async Task<(SubtitleProject Project, string Device)> RecognizeAsync(IPythonEnvironmentLease lease,
        ModelSelection model, MediaInput input, string folder, IProgress<JobProgress> progress, Action<string> log,
        CancellationToken token)
    {
        var pcm = Path.Combine(folder, "audio.pcm");
        var duration = new FileInfo(pcm).Length / 32;
        var output = Path.Combine(folder, "recognition.json");
        var script = Path.Combine(ModelCatalog.PluginDirectory, "Python", "recognize.py");
        progress.Report(new("正在加载 Cohere Transcribe 2.0…"));
        var lines = InferenceOutput(log, line =>
        {
            if (ReadProgress(line, out var ms))
                progress.Report(new("正在识别语音", Percent(ms, duration),
                    $"{TimeSpan.FromSeconds(ms / 1000):g} / {TimeSpan.FromSeconds(duration / 1000):g}"));
        });
        var result = await lease.RunAsync(new(lease.PythonPath, [script, model.Location, pcm, input.Language, output])
            { StandardOutputReceived = lines.Read }, token);
        lines.Finish();
        EnsureSuccess(result, "语音识别");
        token.ThrowIfCancellationRequested();

        using var stream = File.OpenRead(output);
        var data = ReadRecognition(stream);
        if (data.Segments is null || string.IsNullOrWhiteSpace(data.Device))
            throw new InvalidDataException("未收到完整的识别结果，请重试。");

        var offset = input.Track.OffsetMs;
        var limit = input.DurationMs > 0 ? input.DurationMs : duration + offset;
        var cues = new List<SubtitleLine>();
        foreach (var cue in data.Segments)
        {
            var start = Math.Max(0, cue.StartMs + offset);
            var end = Math.Min(limit, cue.EndMs + offset);
            if (end <= 0 || start >= limit) continue;
            cues.Add(new() { Id = cues.Count + 1, Start = SubtitleProject.FormatTime(start),
                End = SubtitleProject.FormatTime(end), Text = cue.Text, Truncated = cue.Truncated });
        }
        var project = new SubtitleProject(Guid.NewGuid(), input.Path, input.Track.Index, input.Track.Label,
            limit, input.Language, model.Model.Revision, cues.ToArray());
        project.Validate(SubtitleMode.Original);
        return (project, $"Vulkan · {data.Device}");
    }

    internal static async Task<string> TranslateAsync(INodeEnvironmentLease lease, ModelSelection model,
        SubtitleProject project, string target, int? singleId, string folder, IProgress<JobProgress> progress,
        Action<string> log, CancellationToken token)
    {
        var dialogue = project.Dialogue.ToArray();
        var pending = dialogue.Where(line => singleId.HasValue ? line.Id == singleId : line.NeedsTranslation)
            .ToDictionary(line => line.Id);
        var request = Path.Combine(folder, "request.json");
        var output = Path.Combine(folder, "translations.jsonl");
        var segments = dialogue.Select((line, index) => new
        {
            line.Id, line.Text, pauseMs = index == 0 ? 0 : SubtitleProject.PauseBetween(dialogue[index - 1], line),
            translate = pending.ContainsKey(line.Id),
            reviewed = line.Reviewed && !pending.ContainsKey(line.Id) ? line.Translation : null
        });
        await using (var stream = File.Create(request))
            await JsonSerializer.SerializeAsync(stream, new { sourceLanguage = project.Language, targetLanguage = target, segments },
                JsonSerializerOptions.Web, token);

        var script = Path.Combine(ModelCatalog.PluginDirectory, "Node", "translate.mjs");
        var modules = Path.Combine(lease.Directory, "node_modules");
        string? device = null;
        var lines = InferenceOutput(log, line =>
        {
            if (line.StartsWith("CONTEXT ", StringComparison.Ordinal) && int.TryParse(line.AsSpan(8), out var analyzed))
                progress.Report(new("正在分析全片语境和译名", Percent(analyzed, dialogue.Length),
                    $"{analyzed} / {dialogue.Length} 条"));
            else if (line == "READY") progress.Report(new("正在翻译字幕", 0, $"0 / {pending.Count} 条"));
            else if (ReadProgress(line, out var count))
                progress.Report(new("正在翻译字幕", Percent(count, pending.Count), $"{count} / {pending.Count} 条"));
            else if (line.StartsWith("DEVICE ", StringComparison.Ordinal)) device = line[7..];
        });
        progress.Report(new("正在加载 Index 翻译模型…"));
        ProcessResult result;
        try
        {
            result = await lease.RunAsync(new(lease.NodePath, ["--preserve-symlinks", script, modules, model.Location, request, output])
                { StandardOutputReceived = lines.Read }, token);
            lines.Finish();
        }
        finally
        {
            // A cancelled process may have written part of the last line. Only merge complete, identified rows.
            if (File.Exists(output)) Merge(output, pending, model.Model.Revision, token);
        }
        EnsureSuccess(result, "翻译");
        if (pending.Count != 0 || string.IsNullOrWhiteSpace(device))
            throw new InvalidDataException("翻译结果不完整，请检查草稿并重试未完成的部分。");
        return device;
    }

    private static void Merge(string output, Dictionary<int, SubtitleLine> pending, string revision, CancellationToken token)
    {
        foreach (var row in File.ReadLines(output))
        {
            Translation? entry;
            try { entry = JsonSerializer.Deserialize<Translation>(row, JsonSerializerOptions.Web); }
            catch (JsonException)
            {
                token.ThrowIfCancellationRequested();
                throw new InvalidDataException("译文数据不完整，请重试未完成的部分。");
            }
            if (entry is null || string.IsNullOrWhiteSpace(entry.Text) || !pending.Remove(entry.Id, out var line))
                throw new InvalidDataException("译文为空或编号不匹配，已停止合并。请核对草稿。");
            line.ApplyTranslation(entry.Text, revision);
        }
    }

    private static Recognition ReadRecognition(Stream stream)
    {
        try
        {
            if (JsonSerializer.Deserialize<Recognition>(stream, JsonSerializerOptions.Web) is { } value) return value;
        }
        catch (JsonException) { }
        throw new InvalidDataException("识别结果格式异常，请重新生成。");
    }

    private static OutputLines InferenceOutput(Action<string> log, Action<string> handle) => new(line =>
    {
        if (line.StartsWith("STATS ", StringComparison.Ordinal)) log(line[6..]);
        else handle(line);
    });

    private static bool ReadProgress(string line, out long value)
    {
        const string prefix = "PROGRESS ";
        value = 0;
        return line.StartsWith(prefix, StringComparison.Ordinal) && long.TryParse(line.AsSpan(prefix.Length), out value);
    }

    internal static double? Percent(long current, long total) =>
        total > 0 ? Math.Clamp(100d * current / total, 0, 100) : null;

    private static void EnsureSuccess(ProcessResult result, string stage)
    {
        if (result.ExitCode == 0) return;
        const string prefix = "SUBTITLE_ERROR: ";
        var error = result.StandardError.Split('\n').LastOrDefault(line => line.StartsWith(prefix, StringComparison.Ordinal));
        throw new InvalidOperationException(error is null
            ? $"{stage}进程异常退出（退出码 {result.ExitCode}），请检查显卡驱动和运行环境。" : error[prefix.Length..].Trim());
    }
}

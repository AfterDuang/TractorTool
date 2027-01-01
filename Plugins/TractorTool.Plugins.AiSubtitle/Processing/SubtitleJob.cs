using System.Diagnostics;
using TractorTool.Contracts;
using TractorTool.Contracts.Packages;
using TractorTool.Contracts.Processes;
using TractorTool.Contracts.Tasks;

namespace TractorTool.Plugins.AiSubtitle.Processing;

// Only the foreground subtitle workflow can reuse these host leases. No process stays resident.
internal sealed class SubtitleEnvironments : IDisposable
{
    internal IPythonEnvironmentLease? Python { get; set; }
    internal INodeEnvironmentLease? Node { get; set; }

    public void Dispose()
    {
        Node?.Dispose();
        Python?.Dispose();
    }
}

internal sealed class SubtitleJob(PluginContext context, ProjectStore store, IProgress<JobProgress> local)
{
    private readonly IExternalPackageService _packages = context.Packages ?? throw new NotSupportedException("宿主未提供依赖服务。");
    private readonly IProcessRunner _runner = context.Processes ?? throw new NotSupportedException("宿主未提供进程服务。");
    private readonly IBackgroundTaskService _tasks = context.Tasks ?? throw new NotSupportedException("宿主未提供任务服务。");

    internal SubtitleProject? Result { get; private set; }
    internal bool Unsaved { get; private set; }

    internal sealed class InstallationDeclinedException : OperationCanceledException { }

    private void Log(string message) => context.Log.Write(AppLogLevel.Info, context.PluginId, message);

    private void Save(SubtitleProject project)
    {
        Result = project;
        Unsaved = true;
        store.Save(project);
        Unsaved = false;
    }

    private async Task<IPackageLease> ToolsAsync(CancellationToken token)
    {
        local.Report(new("正在准备 FFmpeg 和 ffprobe…"));
        return await _packages.TryRequestAsync(Media.Package, token) ?? throw new InstallationDeclinedException();
    }

    private async Task<IPythonEnvironmentLease> PythonAsync(CancellationToken token)
    {
        local.Report(new("正在检查 Python 识别环境…"));
        return await _packages.TryRequestPythonAsync("recognition", token) ?? throw new InstallationDeclinedException();
    }

    private async Task<INodeEnvironmentLease> NodeAsync(CancellationToken token)
    {
        local.Report(new("正在检查 Node 翻译环境…"));
        return await _packages.TryRequestNodeAsync("translation", token) ?? throw new InstallationDeclinedException();
    }

    internal async Task<MediaInfo> ProbeAsync(string path, CancellationToken token)
    {
        using var tools = await ToolsAsync(token);
        local.Report(new("正在读取音轨…"));
        return await Media.ProbeAsync(_runner, tools, path, token);
    }

    internal async Task<string> PrepareAsync(bool recognition, CancellationToken token)
    {
        Log(recognition ? "正在准备语音识别环境（FFmpeg、Python）。" : "正在准备对白翻译环境（Node）。");
        if (recognition)
        {
            using var tools = await ToolsAsync(token);
            using var python = await PythonAsync(token);
            return "FFmpeg 和 Python 识别环境已就绪。";
        }
        using var node = await NodeAsync(token);
        return "Node 翻译环境已就绪。";
    }

    internal async Task<string> GenerateAsync(SubtitleEnvironments environments, MediaInput input, ModelSelection recognition,
        ModelSelection? translation, string target, CancellationToken token)
    {
        Log("正在检查生成字幕所需的音轨、模型和运行环境。");
        var timer = Stopwatch.StartNew();
        using var tools = await ToolsAsync(token);
        local.Report(new("正在确认所选音轨…"));
        var media = await Media.ProbeAsync(_runner, tools, input.Path, token);
        if (!media.Tracks.Contains(input.Track) || input.DurationMs != media.DurationMs)
            throw new InvalidDataException("媒体信息已变化，请重新选择文件。");
        var probe = timer.Elapsed;
        recognition.Verify(local, token);
        translation?.Verify(local, token);
        var verified = timer.Elapsed;
        var python = environments.Python ??= await PythonAsync(token);
        if (translation is not null) environments.Node ??= await NodeAsync(token);
        Log($"音轨检查 {probe.TotalSeconds:F2} 秒 · 模型校验 {(verified - probe).TotalSeconds:F2} 秒 · 环境准备 {(timer.Elapsed - verified).TotalSeconds:F2} 秒");

        return await RunAsync("生成字幕", async (folder, progress, ct) =>
        {
            progress.Report(new("正在提取音轨"));
            timer.Restart();
            await Media.ExtractAsync(_runner, tools, input.Path, input.Track, Path.Combine(folder, "audio.pcm"),
                ms => progress.Report(new("正在提取音轨", Inference.Percent(ms, input.DurationMs - input.Track.OffsetMs))), ct);
            Log($"音轨提取 {timer.Elapsed.TotalSeconds:F2} 秒");
            var (project, device) = await Inference.RecognizeAsync(python, recognition, input, folder, progress, Log, ct);
            Save(project);
            var gaps = project.GapCount;
            var summary = $"已生成 {project.Lines.Length - gaps} 条原文 · {device}";
            if (gaps > 0) summary += $" · {gaps} 段识别截断，请在校对页补写原文";
            if (translation is null) return summary;
            var translated = await TranslateCoreAsync(environments.Node!, translation, project, target, null, folder, progress, ct);
            return $"{summary} · {translated}";
        }, token);
    }

    internal async Task<string> TranslateAsync(SubtitleEnvironments environments, SubtitleProject project, ModelSelection translation,
        string target, int? singleId, CancellationToken token)
    {
        Log("正在检查翻译所需的原文、模型和运行环境。");
        project.Validate(SubtitleMode.Original);
        var timer = Stopwatch.StartNew();
        translation.Verify(local, token);
        var verified = timer.Elapsed;
        var node = environments.Node ??= await NodeAsync(token);
        Log($"模型校验 {verified.TotalSeconds:F2} 秒 · 环境准备 {(timer.Elapsed - verified).TotalSeconds:F2} 秒");
        return await RunAsync(singleId.HasValue ? "重译所选字幕" : "翻译字幕",
            (folder, progress, ct) => TranslateCoreAsync(node, translation, project, target, singleId, folder, progress, ct), token);
    }

    private async Task<string> TranslateCoreAsync(INodeEnvironmentLease node, ModelSelection model, SubtitleProject project,
        string target, int? singleId, string folder, IProgress<JobProgress> progress, CancellationToken token)
    {
        project.SelectLanguage(target);
        try
        {
            var device = await Inference.TranslateAsync(node, model, project, target, singleId, folder, progress, Log, token);
            if (singleId is null) project.Validate(SubtitleMode.Translated);
            return $"已翻译 · {device}";
        }
        finally
        {
            Save(project);
        }
    }

    private Task<string> RunAsync(string title, Func<string, IProgress<JobProgress>, CancellationToken, Task<string>> execute,
        CancellationToken token) =>
        JobProgress.RunAsync(_tasks, title, local, async (progress, ct) =>
        {
            var folder = Directory.CreateTempSubdirectory("TractorTool-Subtitle-");
            try { return await execute(folder.FullName, progress, ct); }
            finally
            {
                try
                {
                    // Remove the Windows junction itself, including when the Node process was cancelled.
                    var modules = Path.Combine(folder.FullName, "node_modules");
                    if (Directory.Exists(modules)) Directory.Delete(modules);
                    folder.Delete(recursive: true);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    context.Log.Write(AppLogLevel.Warning, context.PluginId, $"字幕临时目录清理失败（{ex.GetType().Name}）。");
                }
            }
        }, token);
}

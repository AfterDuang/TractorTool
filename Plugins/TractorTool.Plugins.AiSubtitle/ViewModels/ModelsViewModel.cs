using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using TractorTool.Contracts;
using TractorTool.Plugins.AiSubtitle.Processing;

namespace TractorTool.Plugins.AiSubtitle.ViewModels;

internal sealed record ModelLocations : IVersionedSettings
{
    public int SchemaVersion { get; init; } = 1;
    public string RecognitionFile { get; init; } = "";
    public string TranslationFile { get; init; } = "";
    public string DownloadRoot { get; init; } = "";
}

internal sealed partial class ModelChoice(ModelsViewModel owner, LocalModel model, bool recognition, string path) : ObservableObject
{
    public ModelsViewModel Owner { get; } = owner;
    public LocalModel Model { get; } = model;
    public bool IsRecognition { get; } = recognition;
    public string Name => IsRecognition ? "Cohere Transcribe 2.0 2B" : "Index-Translate-9B";
    public string Requirements => $"{(IsRecognition ? "语音识别 · Vulkan · FP16" : "对白翻译 · Vulkan · Q8_0")} · {Model.Size}";

    [ObservableProperty, NotifyPropertyChangedFor(nameof(HasModel))] private string _modelPath = path;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(Confirming))] private ModelDownload? _plan;
    public bool Confirming => Plan is not null;
    public bool HasModel => !string.IsNullOrWhiteSpace(ModelPath);
    internal ModelSelection Selection => new(Model, ModelPath);

    [RelayCommand]
    private void Back() => Plan = null;

    [RelayCommand]
    private Task DownloadAsync() => Owner.DownloadAsync(this);
}

// The settings page and missing-model prompts share the same choices and one transfer at a time.
internal sealed class ModelsViewModel : OperationViewModel
{
    private readonly PluginContext _context;
    private ModelLocations _locations;

    internal ModelsViewModel(PluginContext context, ModelCatalog catalog) : base(context)
    {
        _context = context;
        _locations = context.Settings.Load<ModelLocations>("models");
        Recognition = new(this, catalog.Recognition, true, _locations.RecognitionFile);
        Translation = new(this, catalog.Translation, false, _locations.TranslationFile);
    }

    public ModelChoice Recognition { get; }
    public ModelChoice Translation { get; }
    internal string DownloadRoot => _locations.DownloadRoot;

    internal Task PreviewAsync(ModelChoice choice, string root) => RunAsync("正在检查保存位置…", async (_, token) =>
    {
        choice.Plan = null;
        try { choice.Plan = await Task.Run(() => ModelDownload.Inspect(choice.Model, root, _context.Paths), token); }
        catch
        {
            _locations = _locations with { DownloadRoot = "" };
            throw;
        }
        return "";
    });

    internal Task ImportAsync(ModelChoice choice, string path)
    {
        choice.Plan = null;
        return PrepareAsync(choice, path, null);
    }

    internal Task DownloadAsync(ModelChoice choice)
    {
        var plan = choice.Plan!;
        return PrepareAsync(choice, plan.FilePath, plan);
    }

    private Task PrepareAsync(ModelChoice choice, string path, ModelDownload? plan) => RunAsync("正在准备模型文件…", async (progress, token) =>
    {
        var title = (plan?.Remaining > 0 ? "下载 " : "校验 ") + choice.Name;
        try
        {
            var result = await Task.Run(() => JobProgress.RunAsync(_context.Tasks!, title, progress, async (report, ct) =>
            {
                if (plan is null)
                    new ModelSelection(choice.Model, path).Verify(report, ct);
                else
                {
                    Save(_locations with { DownloadRoot = plan.Root });
                    using var client = new HttpClient { Timeout = Timeout.InfiniteTimeSpan };
                    await plan.PrepareAsync(client, report, ct);
                }
                ct.ThrowIfCancellationRequested();
                Save(choice.IsRecognition
                    ? _locations with { RecognitionFile = path }
                    : _locations with { TranslationFile = path });
                return $"{choice.Name} 已就绪。";
            }, token), token);
            choice.ModelPath = path;
            return result;
        }
        finally { choice.Plan = null; }
    }, plan is null ? "已取消模型校验。" : "已取消。再次下载到同一位置可复用已保存的进度。");

    private void Save(ModelLocations updated)
    {
        if (updated == _locations) return;
        _context.Settings.Save("models", updated);
        _locations = updated;
    }
}

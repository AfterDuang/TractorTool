using System.ComponentModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using TractorTool.Contracts;
using TractorTool.Plugins.AiSubtitle.Processing;
using TractorTool.UI;

namespace TractorTool.Plugins.AiSubtitle.ViewModels;

internal sealed partial class SubtitleViewModel : OperationViewModel, IPluginPageLifetime
{
    private readonly PluginContext _context;
    private readonly ProjectStore _store;
    private long _duration;
    private SubtitleProject? _project;
    private bool _dirty;
    private Task? _initialList;
    private SubtitleEnvironments? _idleEnvironments;
    private bool _keepEnvironments;

    internal SubtitleViewModel(PluginContext context, ModelCatalog catalog, ProjectStore store) : base(context)
    {
        _context = context;
        _store = store;
        Defaults = new(context);
        _modeIndex = Defaults.Mode;
        _targetIndex = Defaults.Target;
        Models = new(context, catalog);
        Models.Recognition.PropertyChanged += ModelChanged;
        Defaults.PropertyChanged += (_, args) =>
        {
            if (HasMedia || HasProject || IsBusy) return;
            if (args.PropertyName == nameof(Defaults.Mode)) ModeIndex = Defaults.Mode;
            if (args.PropertyName == nameof(Defaults.Target)) TargetIndex = Defaults.Target;
        };
        Models.Translation.PropertyChanged += ModelChanged;
    }

    public SubtitleDefaults Defaults { get; }
    public ModelsViewModel Models { get; }
    [ObservableProperty, NotifyPropertyChangedFor(nameof(IsCreate), nameof(IsEditor))]
    private int _pageIndex;
    public bool IsCreate => PageIndex == 0;
    public bool IsEditor => PageIndex == 1;

    public string[] SourceNames { get; } = SpeechLanguage.Options.Select(language => language.Name).ToArray();
    public string[] ModeNames { get; } = ["原文", "译文", "双语"];
    public string[] TargetNames { get; } = ["简体中文", "英语", "日语"];
    [ObservableProperty] private int _sourceIndex;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(UsesTranslation))] private int _modeIndex;
    [ObservableProperty] private int _targetIndex;
    public bool UsesTranslation => ModeIndex > 0;
    private string Source => SourceIndex > 0 ? SpeechLanguage.Options[SourceIndex].Code : Track?.Language?.Code ?? "auto";
    private static string TargetCode(int index) => index switch { 0 => "zh", 1 => "en", 2 => "ja", _ => "" };
    private string Target => TargetCode(TargetIndex);
    private SubtitleMode Mode => (SubtitleMode)ModeIndex;

    [ObservableProperty, NotifyPropertyChangedFor(nameof(MediaName), nameof(HasMedia))] private string _mediaPath = "";
    public bool HasMedia => !string.IsNullOrEmpty(MediaPath);
    public string MediaName => HasMedia ? Path.GetFileName(MediaPath) : "选择视频或音频";
    [ObservableProperty] private string _mediaSummary = "";
    [ObservableProperty, NotifyPropertyChangedFor(nameof(HasMultipleTracks))] private AudioTrack[] _tracks = [];
    public bool HasMultipleTracks => Tracks.Length > 1;
    [ObservableProperty] private AudioTrack? _track;

    public string? SourceHint => SourceIndex > 0 || Track is null ? null
        : Track.Language is { } language ? $"将使用音轨标记的{language.Name}。如与对白不符，请手动选择原声语言。"
        : "将自动识别。中文或日语建议手动选择，以获得更细的字幕时间轴。";
    private bool SameLanguage => UsesTranslation && Source == Target;
    public ModelChoice? RequiredModel => SameLanguage ? null
        : !Models.Recognition.HasModel ? Models.Recognition
        : UsesTranslation && !Models.Translation.HasModel ? Models.Translation : null;
    public bool MissingModel => RequiredModel is not null;
    public string SetupHint => SameLanguage ? "目标语言与原声相同，请改用原文或选择其他目标语言。"
        : RequiredModel is { } model
            ? model.IsRecognition ? "首次识别需要 Cohere Transcribe 2.0。已有模型可直接选用。"
                : "翻译需要 Index 模型，也可以先生成原文，稍后再翻译。"
            : UsesTranslation ? "识别后自动保存原文，再翻译为目标语言。" : "生成后可直接导出原文，也可以稍后翻译。";

    partial void OnSourceIndexChanged(int value) => UpdateRequirements();
    partial void OnTrackChanged(AudioTrack? value) => UpdateRequirements();
    partial void OnModeIndexChanged(int value) => UpdateRequirements();

    private void ModelChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(ModelChoice.HasModel)) UpdateRequirements();
    }

    private void UpdateRequirements()
    {
        OnPropertyChanged(nameof(SourceHint));
        OnPropertyChanged(nameof(MissingModel));
        OnPropertyChanged(nameof(RequiredModel));
        OnPropertyChanged(nameof(SetupHint));
        GenerateCommand.NotifyCanExecuteChanged();
    }

    [RelayCommand]
    private void Create() => PageIndex = 0;

    [RelayCommand]
    private Task PrepareAsync(ModelChoice choice) =>
        RunAsync("正在检查环境…", (progress, token) =>
            Task.Run(() => new SubtitleJob(_context, _store, progress).PrepareAsync(choice.IsRecognition, token), token),
            operationName: choice.IsRecognition ? "准备识别环境" : "准备翻译环境");

    internal Task SelectMediaAsync(string path) => RunAsync("正在读取媒体…", async (progress, token) =>
    {
        var info = await Task.Run(() => new SubtitleJob(_context, _store, progress).ProbeAsync(path, token), token);
        _duration = info.DurationMs;
        MediaPath = path;
        Tracks = info.Tracks;
        Track = Tracks[0];
        MediaSummary = (HasMultipleTracks ? $"{Tracks.Length} 条音轨" : Track.Label) +
            (_duration > 0 ? $"  ·  {TimeSpan.FromSeconds(_duration / 1000):g}" : "");
        return "";
    }, operationName: "读取媒体音轨");

    private bool CanGenerate => Track is not null && !SameLanguage && !MissingModel;

    [RelayCommand(CanExecute = nameof(CanGenerate))]
    private Task GenerateAsync()
    {
        var input = new MediaInput(MediaPath, Track!, _duration, Source);
        var recognition = Models.Recognition.Selection;
        var translation = UsesTranslation ? Models.Translation.Selection : null;
        var target = Target;
        return RunJobAsync((job, environments, token) => job.GenerateAsync(environments, input, recognition, translation, target, token));
    }

    internal async Task TranslateAsync(bool single, Func<int, Task<bool>> confirm)
    {
        if (_project is null || single && SelectedLine is not { IsGap: false }) return;
        if (_project.Language == Target)
        {
            Show("目标语言与原文相同，请选择其他语言。", true);
            return;
        }
        if (!single && !Lines.Any(line => line.NeedsTranslation))
        {
            Show(GapCount > 0 ? "已有原文均已翻译。补写原文后可继续翻译。" : "译文已齐全。可选择单条重译或直接导出。");
            return;
        }
        if (!Models.Translation.HasModel)
        {
            Show("请先在「设置 → 插件设置 → AI 字幕」中准备翻译模型。");
            return;
        }
        var replacements = single ? (string.IsNullOrWhiteSpace(SelectedLine?.Translation) ? 0 : 1)
            : _project.Dialogue.Count(line => line.IsStale && !string.IsNullOrWhiteSpace(line.Translation));
        if (replacements > 0 && !await confirm(replacements)) return;
        var project = _project.Copy();
        var translation = Models.Translation.Selection;
        var target = Target;
        var singleId = single ? SelectedLine?.Id : null;
        await RunJobAsync((job, environments, token) => job.TranslateAsync(environments, project, translation, target, singleId, token));
    }

    private Task RunJobAsync(Func<SubtitleJob, SubtitleEnvironments, CancellationToken, Task<string>> execute) =>
        RunAsync("正在准备字幕任务…", async (progress, token) =>
        {
            var job = new SubtitleJob(_context, _store, progress);
            // Only one job runs at a time. Navigation can release idle leases, never the job's.
            var environments = _idleEnvironments ?? new SubtitleEnvironments();
            _idleEnvironments = null;
            _keepEnvironments = true;
            try
            {
                await SaveEditsAsync();
                var result = await Task.Run(() => execute(job, environments, token), token);
                if (_keepEnvironments) _idleEnvironments = environments;
                return result;
            }
            finally
            {
                if (_idleEnvironments is null) environments.Dispose();
                if (job.Result is { } saved)
                {
                    var selected = _project?.Id == saved.Id ? SelectedLine?.Id : null;
                    BindProject(saved, selected, job.Unsaved);
                    PageIndex = 1;
                    if (_initialList is not null) await _initialList;
                    await LoadEntriesAsync();
                }
            }
        }, "已取消。已保存的原文和已完成的译文可在「校对与导出」中继续使用。");

    [ObservableProperty] private ProjectEntry[] _entries = [];
    [ObservableProperty, NotifyCanExecuteChangedFor(nameof(OpenCommand))] private ProjectEntry? _entry;
    [ObservableProperty] private SubtitleLine? _selectedLine;
    public bool HasProject => _project is not null;
    public SubtitleLine[] Lines => _project?.Lines ?? [];
    internal int GapCount => _project?.GapCount ?? 0;
    public string? GapAction => GapCount switch { 0 => null, var count => $"定位待补原文（{count}）" };
    public string ProjectSummary => _project is null ? "" :
        $"{Path.GetFileName(_project.MediaPath)} · {_project.TrackLabel} · {(_project.Language == "auto" ? "自动" : _project.Language)} · {Lines.Length - GapCount} 条原文" +
        (_dirty ? " · 未保存" : "");

    partial void OnPageIndexChanged(int value)
    {
        if (value == 1 && !HasProject) _initialList ??= LoadEntriesAsync();
    }

    private async Task LoadEntriesAsync()
    {
        try { await RefreshAsync(); }
        catch (Exception ex) { ShowFailure("读取草稿列表", ex); }
    }

    private async Task RefreshAsync()
    {
        Entries = await Task.Run(_store.List);
        Entry = Entries.FirstOrDefault(entry => entry.Id == _project?.Id) ?? Entries.FirstOrDefault();
    }

    private void BindProject(SubtitleProject? project, int? selected = null, bool dirty = false)
    {
        foreach (var line in Lines) line.PropertyChanged -= LineChanged;
        _project = project;
        _project?.SelectLanguage(Target);
        foreach (var line in Lines) line.PropertyChanged += LineChanged;
        _dirty = dirty;
        OnPropertyChanged(nameof(HasProject));
        OnPropertyChanged(nameof(ProjectSummary));
        OnPropertyChanged(nameof(GapAction));
        OnPropertyChanged(nameof(Lines));
        SelectedLine = Lines.FirstOrDefault(line => line.Id == selected)
            ?? Lines.FirstOrDefault(line => line.IsGap) ?? Lines.FirstOrDefault();
    }

    internal void SelectNextGap()
    {
        var gaps = Lines.Where(line => line.IsGap);
        var current = SelectedLine?.Id ?? 0;
        SelectedLine = gaps.FirstOrDefault(line => line.Id > current) ?? gaps.FirstOrDefault();
    }

    partial void OnTargetIndexChanged(int value)
    {
        UpdateRequirements();
        foreach (var line in Lines)
        {
            line.PropertyChanged -= LineChanged;
            line.SelectLanguage(Target);
            line.PropertyChanged += LineChanged;
        }
    }

    private void LineChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(SubtitleLine.IsGap))
        {
            OnPropertyChanged(nameof(GapAction));
            OnPropertyChanged(nameof(ProjectSummary));
            return;
        }
        if (_dirty || e.PropertyName is not (nameof(SubtitleLine.Start) or nameof(SubtitleLine.End)
            or nameof(SubtitleLine.Text) or nameof(SubtitleLine.Translation))) return;
        _dirty = true;
        OnPropertyChanged(nameof(ProjectSummary));
    }

    [RelayCommand]
    private void Confirm() => SelectedLine?.ConfirmTranslation();

    private bool HasEntry => Entry is not null;
    [RelayCommand(CanExecute = nameof(HasEntry))]
    private Task OpenAsync()
    {
        var id = Entry!.Id;
        return RunAsync("正在读取草稿…", async (_, token) =>
        {
            await SaveEditsAsync();
            var project = await Task.Run(() => _store.Open(id), token);
            var targets = project.Dialogue.SelectMany(line => line.Translations.Keys).ToHashSet();
            if (targets.Count == 0) ModeIndex = 0;
            else
            {
                if (!targets.Contains(Target))
                    TargetIndex = Enumerable.Range(0, TargetNames.Length).FirstOrDefault(i => targets.Contains(TargetCode(i)));
                if (!UsesTranslation) ModeIndex = (int)SubtitleMode.Bilingual;
            }
            BindProject(project);
            return "";
        }, operationName: "打开草稿");
    }

    internal Task DeleteAsync(Guid id) => RunAsync("正在删除草稿…", async (_, token) =>
    {
        await Task.Run(() => _store.Delete(id), token);
        if (_project?.Id == id) BindProject(null);
        await RefreshAsync();
        return "已删除所选草稿。";
    }, operationName: "删除草稿");

    [RelayCommand]
    private Task SaveAsync() => RunAsync("正在保存草稿…", async (_, _) =>
    {
        await SaveEditsAsync();
        await RefreshAsync();
        return "草稿已保存。";
    }, operationName: "保存草稿");

    private async Task SaveEditsAsync()
    {
        if (!_dirty || _project is null) return;
        var snapshot = _project.Copy();
        await Task.Run(() => _store.Save(snapshot));
        _dirty = false;
        OnPropertyChanged(nameof(ProjectSummary));
    }

    internal string? OutputPath
    {
        get
        {
            if (_project is null) return null;
            _project.Validate(Mode);
            var code = Mode switch
            {
                SubtitleMode.Original => _project.Language,
                SubtitleMode.Translated => Target,
                _ => $"{_project.Language}-{Target}"
            };
            return Path.ChangeExtension(_project.MediaPath, $"{code}.srt");
        }
    }

    internal Task ExportAsync(string path, bool overwrite) => RunAsync("正在导出字幕…", async (_, token) =>
    {
        await SaveEditsAsync();
        var snapshot = _project!.Copy();
        var mode = Mode;
        await Task.Run(() => ProjectStore.Export(snapshot, mode, path, overwrite), token);
        return $"已导出 {path}";
    }, operationName: "导出 SRT");

    public void OnNavigatedFrom()
    {
        _keepEnvironments = false;
        _idleEnvironments?.Dispose();
        _idleEnvironments = null;
    }

    internal async Task StopAsync()
    {
        OnNavigatedFrom();
        await Task.WhenAll(StopOperationAsync(), Models.StopOperationAsync(), Defaults.PendingSave, _initialList ?? Task.CompletedTask);
        await SaveEditsAsync();
    }
}

using System.Globalization;
using System.Text.Json.Serialization;
using CommunityToolkit.Mvvm.ComponentModel;

namespace TractorTool.Plugins.AiSubtitle.Processing;

internal enum SubtitleMode { Original, Translated, Bilingual }

internal sealed record SubtitleProject(Guid Id, string MediaPath, int TrackIndex, string TrackLabel,
    long DurationMs, string Language, string RecognitionRevision, SubtitleLine[] Lines)
{
    [JsonRequired] public int SchemaVersion { get; init; } = 1;

    public SubtitleProject Copy() => this with { Lines = Lines.Select(line => line.Copy()).ToArray() };

    internal int GapCount => Lines.Count(line => line.IsGap);
    internal IEnumerable<SubtitleLine> Dialogue => Lines.Where(line => !line.IsGap);

    internal static long PauseBetween(SubtitleLine previous, SubtitleLine next) =>
        ParseTime(next.Start, next.Id) - ParseTime(previous.End, previous.Id);

    public void SelectLanguage(string language)
    {
        foreach (var line in Lines) line.SelectLanguage(language);
    }

    public void Validate(SubtitleMode mode)
    {
        if (Lines.Length == 0) throw new InvalidDataException("没有可用的字幕，请检查音轨或识别语言。");
        if (!Dialogue.Any()) throw new InvalidDataException("识别结果被截断，未取得可用原文。请检查音轨或手动选择原声语言后重试。");
        var ids = new HashSet<int>();
        long previousEnd = 0;
        foreach (var line in Lines)
        {
            if (line.Id <= 0 || !ids.Add(line.Id)) throw new InvalidDataException("字幕编号无效或重复。");
            var start = ParseTime(line.Start, line.Id);
            var end = ParseTime(line.End, line.Id);
            if (start < previousEnd) throw new InvalidDataException($"第 {line.Id} 条字幕与前一条重叠，请调整时间。");
            if (end <= start) throw new InvalidDataException($"第 {line.Id} 条字幕的结束时间必须晚于开始时间。");
            if (DurationMs > 0 && end > DurationMs) throw new InvalidDataException($"第 {line.Id} 条字幕超出了媒体时长。");
            previousEnd = end;
            if (line.IsGap) continue;
            if (string.IsNullOrWhiteSpace(line.Text)) throw new InvalidDataException($"第 {line.Id} 条字幕缺少原文。");
            if (mode != SubtitleMode.Original && line.NeedsTranslation)
                throw new InvalidDataException($"第 {line.Id} 条字幕的译文缺失或待确认，请先校对或重新翻译。");
        }
    }

    public static string FormatTime(long ms) => string.Create(CultureInfo.InvariantCulture,
        $"{ms / 3600000:00}:{ms / 60000 % 60:00}:{ms / 1000 % 60:00},{ms % 1000:000}");

    private static long ParseTime(string value, int id)
    {
        // Use total hours, including durations longer than a day. Round-trip enforces the SRT separators and ranges.
        var parts = value.Split([':', ',']);
        if (parts.Length == 4 && int.TryParse(parts[0], out var hours) && int.TryParse(parts[1], out var minutes) &&
            int.TryParse(parts[2], out var seconds) && int.TryParse(parts[3], out var millis))
        {
            var result = ((hours * 60L + minutes) * 60 + seconds) * 1000 + millis;
            if (result >= 0 && FormatTime(result) == value) return result;
        }
        throw new InvalidDataException($"第 {id} 条字幕时间格式错误，请使用 00:00:00,000。");
    }
}

internal sealed record TranslationEntry(string Text, string Revision, bool Reviewed, bool Stale);

internal sealed partial class SubtitleLine : ObservableObject
{
    private string _language = "";
    private string? _text;

    public int Id { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool Truncated { get; init; }
    [JsonIgnore] public bool IsGap => Truncated && string.IsNullOrWhiteSpace(Text);
    [ObservableProperty] private string _start = "";
    [ObservableProperty] private string _end = "";
    [JsonInclude] internal Dictionary<string, TranslationEntry> Translations { get; private init; } = [];

    public string Text
    {
        get => _text ?? "";
        set
        {
            if (_text == value) return;
            // Initial population (including deserialization) is not an edit.
            if (_text is not null)
                foreach (var (language, entry) in Translations)
                    Translations[language] = entry with { Stale = true };
            var wasGap = IsGap;
            SetProperty(ref _text, value);
            if (wasGap != IsGap) OnPropertyChanged(nameof(IsGap));
            NotifyReviewState();
        }
    }

    private TranslationEntry? Current => Translations.GetValueOrDefault(_language);
    [JsonIgnore] public bool IsStale => Current?.Stale == true;
    [JsonIgnore] public bool Reviewed => !IsGap && Current?.Reviewed == true && !NeedsTranslation;
    [JsonIgnore] public bool NeedsTranslation => !IsGap && (IsStale || string.IsNullOrWhiteSpace(Translation));

    [JsonIgnore]
    public string Translation
    {
        get => Current?.Text ?? "";
        set
        {
            if (Translation != value) SetTranslation(new(value, Current?.Revision ?? "", Reviewed: true, Stale: false));
        }
    }

    public void SelectLanguage(string language)
    {
        if (_language == language) return;
        _language = language;
        NotifyTranslation();
    }

    public void ApplyTranslation(string text, string revision) =>
        SetTranslation(new(text, revision, Reviewed: false, Stale: false));

    public void ConfirmTranslation()
    {
        if (Current is { Stale: true } current && !string.IsNullOrWhiteSpace(current.Text))
            SetTranslation(current with { Reviewed = true, Stale = false });
    }

    internal SubtitleLine Copy() => new()
    {
        Id = Id, Start = Start, End = End, Text = Text, Truncated = Truncated,
        Translations = new(Translations), _language = _language
    };

    private void SetTranslation(TranslationEntry entry)
    {
        if (_language.Length == 0) return;
        Translations[_language] = entry;
        NotifyTranslation();
    }

    private void NotifyTranslation()
    {
        OnPropertyChanged(nameof(Translation));
        NotifyReviewState();
    }

    private void NotifyReviewState()
    {
        OnPropertyChanged(nameof(IsStale));
        OnPropertyChanged(nameof(NeedsTranslation));
        OnPropertyChanged(nameof(Reviewed));
    }
}

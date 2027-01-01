using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using FluentAvalonia.UI.Controls;
using TractorTool.Plugins.AiSubtitle.ViewModels;

namespace TractorTool.Plugins.AiSubtitle.Views;

public partial class SubtitleView : UserControl
{
    public SubtitleView()
    {
        InitializeComponent();
        FileDrop.Attach(MediaDrop);
    }

    internal IImage? Icon { init => HeaderIcon.ImageSource = value; }
    private SubtitleViewModel? Current => IsLoaded && DataContext is SubtitleViewModel { CanEdit: true } model ? model : null;

    private async void ChooseMedia(object? sender, RoutedEventArgs e)
    {
        if (Current is not { } model || TopLevel.GetTopLevel(this)?.StorageProvider is not { } storage) return;
        try
        {
            using var file = (await storage.OpenFilePickerAsync(new() { Title = "选择视频或音频" })).FirstOrDefault();
            if (file is null || Current != model) return;
            await model.SelectMediaAsync(file.TryGetLocalPath() ?? throw new NotSupportedException("请选择本地文件。"));
        }
        catch (Exception ex) { model.ShowFailure("选择媒体文件", ex); }
    }

    private async void DeleteDraft(object? sender, RoutedEventArgs e)
    {
        if (Current is not { Entry: { } entry } model) return;
        if (await ConfirmAsync("删除本地草稿", $"{entry.Label}\n\n将删除这份草稿及其中的校对和翻译。源视频、模型和已导出的字幕会保留。", "删除草稿")
            && Current == model) await model.DeleteAsync(entry.Id);
    }

    private void NextGap(object? sender, RoutedEventArgs e)
    {
        if (Current is not { } model) return;
        model.SelectNextGap();
        if (model.SelectedLine is { } line) Timeline.ScrollIntoView(line);
    }

    private async void Translate(object? sender, RoutedEventArgs e) => await TranslateAsync(false);
    private async void Retranslate(object? sender, RoutedEventArgs e) => await TranslateAsync(true);

    private async Task TranslateAsync(bool single)
    {
        if (Current is not { } model) return;
        await model.TranslateAsync(single, async count =>
            await ConfirmAsync("替换已有译文", $"将重新翻译并覆盖 {count} 条已有译文，包括其中的人工修改。其他语言不受影响。", "重新翻译")
            && Current == model);
    }

    private async void Export(object? sender, RoutedEventArgs e)
    {
        if (Current is not { } model || TopLevel.GetTopLevel(this)?.StorageProvider is not { } storage) return;
        try
        {
            if (model.OutputPath is not { } output) return;
            var gaps = model.GapCount;
            if (gaps > 0 && (!await ConfirmAsync("跳过待补片段？",
                $"还有 {gaps} 段原文待补。导出的 SRT 将跳过这些时间段，草稿中仍会保留它们。", "跳过并导出") || Current != model)) return;
            using var folder = Directory.Exists(Path.GetDirectoryName(output))
                ? await storage.TryGetFolderFromPathAsync(Path.GetDirectoryName(output)!) : null;
            using var file = await storage.SaveFilePickerAsync(new()
            {
                Title = "导出 SRT 字幕", DefaultExtension = "srt", SuggestedStartLocation = folder,
                SuggestedFileName = Path.GetFileName(output), ShowOverwritePrompt = false,
                FileTypeChoices = [new("SRT 字幕") { Patterns = ["*.srt"] }]
            });
            if (file is null || Current != model) return;
            var path = file.TryGetLocalPath() ?? throw new InvalidOperationException("请选择本地文件。");
            var overwrite = File.Exists(path);
            if (overwrite && !await ConfirmAsync("替换字幕文件", $"将覆盖以下文件，原内容无法恢复。\n\n{path}", "替换文件")) return;
            if (Current == model) await model.ExportAsync(path, overwrite);
        }
        catch (Exception ex) { model.ShowFailure("准备导出字幕", ex); }
    }

    private async Task<bool> ConfirmAsync(string title, string message, string accept)
    {
        if (TopLevel.GetTopLevel(this) is not Window owner) return false;
        var dialog = new FAContentDialog
        {
            Title = title, Content = new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap },
            PrimaryButtonText = accept, CloseButtonText = "取消", DefaultButton = FAContentDialogButton.None
        };
        return await dialog.ShowAsync(owner) == FAContentDialogResult.Primary;
    }
}

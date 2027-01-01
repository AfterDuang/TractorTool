using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Platform.Storage;
using TractorTool.Plugins.AiSubtitle.ViewModels;

namespace TractorTool.Plugins.AiSubtitle.Views;

internal static class FileDrop
{
    internal static void Attach(Border zone)
    {
        OperationViewModel? Active() => zone.DataContext switch
        {
            SubtitleViewModel { CanEdit: true } media => media,
            ModelChoice { Owner.CanEdit: true } choice => choice.Owner,
            _ => null
        };

        zone.AddHandler(DragDrop.DragOverEvent, (_, e) =>
        {
            var accepted = Active() is not null && e.DataTransfer.Contains(DataFormat.File);
            e.DragEffects = accepted ? DragDropEffects.Copy : DragDropEffects.None;
            zone.Opacity = accepted ? 0.75 : 1;
            e.Handled = true;
        });
        zone.AddHandler(DragDrop.DragLeaveEvent, (_, _) => zone.Opacity = 1);
        zone.AddHandler(DragDrop.DropEvent, async (_, e) =>
        {
            zone.Opacity = 1;
            e.Handled = true;
            e.DragEffects = DragDropEffects.None;
            if (Active() is not { } operation) return;
            try
            {
                var choice = zone.DataContext as ModelChoice;
                var items = e.DataTransfer.TryGetFiles()?.Take(2).ToArray();
                if (items is not [IStorageFile item] || item.TryGetLocalPath() is not { } path)
                {
                    operation.Show(choice is null ? "请一次拖入一个音频或视频文件。" : $"请拖入 {choice.Model.File.Name}。", true);
                    return;
                }
                e.DragEffects = DragDropEffects.Copy;
                if (choice is not null) await choice.Owner.ImportAsync(choice, path);
                else if (operation is SubtitleViewModel media) await media.SelectMediaAsync(path);
            }
            catch (Exception ex) { operation.ShowFailure("读取拖入的文件", ex); }
        });
    }
}

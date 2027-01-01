using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using TractorTool.Plugins.AiSubtitle.ViewModels;

namespace TractorTool.Plugins.AiSubtitle.Views;

public partial class ModelCard : UserControl
{
    public ModelCard()
    {
        InitializeComponent();
        FileDrop.Attach(ModelDrop);
    }

    private ModelChoice? Current => IsLoaded && DataContext is ModelChoice { Owner.CanEdit: true } choice ? choice : null;

    private async void DownloadModel(object? sender, RoutedEventArgs e)
    {
        if (Current is not { } choice) return;
        if (choice.Owner.DownloadRoot.Length > 0) await PreviewAsync(choice, choice.Owner.DownloadRoot);
        else await ChooseAsync(location: true);
    }

    private async void ChooseModel(object? sender, RoutedEventArgs e) => await ChooseAsync(location: false);
    private async void ChooseLocation(object? sender, RoutedEventArgs e) => await ChooseAsync(location: true);

    private async Task PreviewAsync(ModelChoice choice, string folder)
    {
        await choice.Owner.PreviewAsync(choice, folder);
        if (Current == choice && choice.Confirming)
            Dispatcher.UIThread.Post(() => Actions.BringIntoView(), DispatcherPriority.Loaded);
    }

    private async Task ChooseAsync(bool location)
    {
        if (Current is not { } choice || TopLevel.GetTopLevel(this)?.StorageProvider is not { } storage) return;
        try
        {
            using IStorageItem? item = location
                ? (await storage.OpenFolderPickerAsync(new() { Title = "选择模型保存位置" })).FirstOrDefault()
                : (await storage.OpenFilePickerAsync(new()
                {
                    Title = $"选择 {choice.Name} 的 GGUF 文件",
                    FileTypeFilter = [new("GGUF 模型") { Patterns = ["*.gguf"] }]
                })).FirstOrDefault();
            if (item is null || Current != choice) return;
            var path = item.TryGetLocalPath() ?? throw new NotSupportedException("请选择本地文件。");
            if (location) await PreviewAsync(choice, path);
            else await choice.Owner.ImportAsync(choice, path);
        }
        catch (Exception ex) { choice.Owner.ShowFailure("选择模型位置", ex); }
    }
}

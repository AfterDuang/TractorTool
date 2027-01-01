using Avalonia.Media.Imaging;
using Avalonia.Threading;
using TractorTool.Contracts;
using TractorTool.Plugins.AiSubtitle.Processing;
using TractorTool.Plugins.AiSubtitle.ViewModels;
using TractorTool.Plugins.AiSubtitle.Views;
using TractorTool.UI;

namespace TractorTool.Plugins.AiSubtitle;

public sealed class AiSubtitlePlugin : IPlugin, IPluginUiModule
{
    private SubtitleViewModel? _model;
    private Bitmap? _icon;

    public async ValueTask InitializeAsync(PluginContext context, CancellationToken cancellationToken)
    {
        var catalog = await ModelCatalog.LoadAsync(cancellationToken).ConfigureAwait(false);
        var icon = Path.Combine(ModelCatalog.PluginDirectory, "Assets", "icon.png");
        if (File.Exists(icon)) _icon = new Bitmap(icon);
        var store = new ProjectStore(context.Paths.GetPluginDataDirectory(context.PluginId));
        _model = new SubtitleViewModel(context, catalog, store);
    }

    public void RegisterPages(IPluginPageRegistry registry)
    {
        var model = _model ?? throw new InvalidOperationException("插件未初始化。");
        registry.AddNavigationPage("subtitles", "AI 字幕", () => new SubtitleView { DataContext = model, Icon = _icon },
            new PluginPageOptions(ToolIconKind.Video, "在本机识别、翻译和校对音视频对白，导出 SRT 字幕。")
            { UsesCustomHeader = true, IconPath = "Assets/icon.png" });
        registry.AddSettingsPage("settings", "AI 字幕", () => new SubtitleSettingsView { DataContext = model },
            new PluginPageOptions(ToolIconKind.Video, "管理识别和翻译模型、运行环境与默认字幕选项。")
            { IconPath = "Assets/icon.png" });
    }

    public async ValueTask StopAsync(CancellationToken cancellationToken)
    {
        if (_model is { } model) await Dispatcher.UIThread.InvokeAsync(model.StopAsync);
    }

    public ValueTask DisposeAsync()
    {
        _model = null;
        _icon?.Dispose();
        _icon = null;
        return ValueTask.CompletedTask;
    }
}

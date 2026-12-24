using TractorTool.Contracts;
using TractorTool.Plugins.PsToAe.ViewModels;
using TractorTool.Plugins.PsToAe.Views;
using TractorTool.UI;

namespace TractorTool.Plugins.PsToAe;

public sealed class PsToAePlugin : IPlugin, IPluginUiModule
{
    private TransferViewModel? _model;

    public ValueTask InitializeAsync(PluginContext context, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        _model = new TransferViewModel(context);
        return ValueTask.CompletedTask;
    }

    public void RegisterPages(IPluginPageRegistry registry)
    {
        var model = _model ?? throw new InvalidOperationException("插件未初始化。");
        registry.AddNavigationPage("transfer", "PS图层导入AE", () => new TransferView { DataContext = model },
            new PluginPageOptions(ToolIconKind.Palette, "将 Photoshop 选中的图层和组原位导入当前 AE 合成。")
            { IconPath = "Assets/icon.png" });
    }

    public ValueTask StopAsync(CancellationToken cancellationToken) => new(_model?.StopAsync() ?? Task.CompletedTask);

    public ValueTask DisposeAsync()
    {
        _model = null;
        return ValueTask.CompletedTask;
    }
}

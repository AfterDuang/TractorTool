using Avalonia.Controls;

namespace TractorTool.Plugins.PsToAe.Views;

public partial class TransferView : UserControl
{
    public TransferView()
    {
        InitializeComponent();
        // 导出中允许翻阅长详情，结束时让结果和素材目录回到可视区。
        Result.PropertyChanged += (_, change) =>
        {
            if (change.Property == IsVisibleProperty && Result.IsVisible) Details.ScrollToHome();
        };
    }
}

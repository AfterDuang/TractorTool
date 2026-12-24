using System.Diagnostics;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using TractorTool.Contracts;
using TractorTool.Contracts.Tasks;
using TractorTool.Plugins.PsToAe.Transfer;

namespace TractorTool.Plugins.PsToAe.ViewModels;

public sealed record TransferPreview(string SourceTitle, string SourceDetails, string TargetTitle, string TargetDetails,
    string Summary, string Names, bool DifferentSize);

public sealed partial class TransferViewModel : ObservableObject
{
    private readonly PluginContext _context;
    private bool _stopped;
    private bool _imported;

    [ObservableProperty] private TransferPreview? _preview;
    [ObservableProperty] private string _notes = "";
    [ObservableProperty] private string _importWarning = "";
    [ObservableProperty] private bool _splitGroups = true;
    [ObservableProperty] private bool _editableStyles = true;
    [ObservableProperty] private bool _fullCanvas = true;
    [ObservableProperty] private string _outputPath = "";
    [ObservableProperty] private string _status = "";
    [ObservableProperty] private bool _hasError;
    [ObservableProperty] private bool _canCancel;
    [ObservableProperty] private double? _percent;
    [ObservableProperty, NotifyCanExecuteChangedFor(nameof(InspectCommand), nameof(ImportCommand))]
    private bool _isBusy;

    public AsyncRelayCommand InspectCommand { get; }
    public AsyncRelayCommand ImportCommand { get; }

    public TransferViewModel(PluginContext context)
    {
        _context = context;
        InspectCommand = new AsyncRelayCommand(token => RunAsync(false, token), CanRun);
        ImportCommand = new AsyncRelayCommand(token => RunAsync(true, token), CanRun);
    }

    private bool CanRun() => !IsBusy && !_stopped;

    partial void OnSplitGroupsChanged(bool value) => InvalidatePreview();
    partial void OnEditableStylesChanged(bool value) => InvalidatePreview();
    partial void OnFullCanvasChanged(bool value) => InvalidatePreview();

    private void InvalidatePreview()
    {
        // 纯调整层可能没有 PNG，仍需保留导入结果及提醒。
        if (Preview == null || _imported) return;
        ResetPreview();
        if (!HasError) Status = "导入方式已更改，可重新预览或直接导入。";
    }

    private void ResetPreview()
    {
        _imported = false;
        Preview = null;
        Notes = ImportWarning = "";
    }

    private void ShowPreview(LayerTransfer transfer)
    {
        var (source, target, _) = transfer;
        var doc = source.Document;
        var count = source.Items.Length;
        var names = source.Items.Take(6).Select(x => x.Children != null ? $"{x.Name}（组）" : x.Name);
        var masks = source.Files.Count(x => x.Mask);
        var exportSummary = masks > 0 ? $"{source.Files.Length - masks} 张底图 · {masks} 个蒙版" : $"{source.Files.Length} 张 PNG";
        Preview = new(doc.DocumentName, $"Photoshop · {doc.Width} × {doc.Height}",
            $"{target.Name} · {Path.GetFileName(target.ProjectPath)}", $"After Effects · {target.Width} × {target.Height}",
            $"{count} 项 · {exportSummary}",
            string.Join("、", names) + (count > 6 ? "…" : ""),
            doc.Width != target.Width || doc.Height != target.Height);
        ShowDetails(source.Notes, source.Warnings);
    }

    private void ShowDetails(string[] notes, string[] warnings)
    {
        ImportWarning = warnings.Length switch
        {
            0 => "",
            1 => warnings[0],
            _ => $"{warnings[0]}。另有 {warnings.Length - 1} 条提示，展开详情查看。"
        };
        Notes = string.Join(Environment.NewLine, warnings.Skip(1).Concat(notes));
    }

    private async Task RunAsync(bool import, CancellationToken cancellationToken)
    {
        if (!CanRun()) return;
        using var operation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _context.ApplicationStopping);
        var token = operation.Token;
        IsBusy = CanCancel = true;
        HasError = false;
        Percent = null;
        ResetPreview();
        OutputPath = "";
        Status = "正在读取 Photoshop 选择和 AE 当前合成…";
        try
        {
            var transfer = await LayerTransfer.InspectAsync(SplitGroups, EditableStyles, FullCanvas, token);
            token.ThrowIfCancellationRequested();
            ShowPreview(transfer);
            if (import) await ImportAsync(transfer, token);
            else Status = "已预览。导入时会重新读取两端的选择。";
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { Status = "操作已取消。"; }
        catch (Exception ex)
        {
            HasError = true;
            Status = ex.Message;
            _context.Log.Write(_context.PluginId, "图层传输失败。", ex);
        }
        finally
        {
            CanCancel = IsBusy = false;
        }
    }

    private async Task ImportAsync(LayerTransfer transfer, CancellationToken token)
    {
        var tasks = _context.Tasks ?? throw new InvalidOperationException("宿主未提供任务服务。");
        var source = transfer.Source;
        Status = "正在准备导出…";
        using var job = await tasks.QueueAsync(new(Guid.NewGuid(), $"PS图层导入AE · {source.Items.Length} 项"), token);
        string? publishedDirectory = null;
        string[] warnings = [];
        var snapshot = await job.RunAsync(async (progress, stop) =>
        {
            var result = await transfer.ImportAsync((update, directory) =>
            {
                publishedDirectory = directory;
                // 宿主按阶段变更和百分比记录日志，逐层进度只在插件页显示。
                progress.Report(directory == null ? new(update.Percent, "正在从 Photoshop 导出") : update);
                Dispatcher.UIThread.Post(() =>
                {
                    if (!IsBusy || token.IsCancellationRequested) return;
                    Percent = update.Percent;
                    Status = update.Message;
                    if (directory != null) CanCancel = false;
                });
            }, stop);
            warnings = result.Warnings;
            return result.Summary;
        });
        // 交付后即使 AE 没有回执，PNG 也已保留。共享目录本身不能证明本批有素材。
        OutputPath = publishedDirectory ?? "";
        switch (snapshot.State)
        {
            case BackgroundTaskState.Succeeded:
                _imported = true;
                ShowDetails(source.Notes, warnings);
                Status = $"{snapshot.Result} 可在 AE 中一次撤销。";
                break;
            case BackgroundTaskState.Cancelled:
                Status = "已取消导入。";
                break;
            default:
                HasError = true;
                Status = snapshot.Error ?? snapshot.Message;
                break;
        }
    }

    [RelayCommand]
    private void Cancel()
    {
        CanCancel = false;
        Status = "正在取消，等待当前脚本结束…";
        ImportCommand.Cancel();
        InspectCommand.Cancel();
    }

    [RelayCommand]
    private void OpenOutput()
    {
        if (OutputPath.Length == 0) return;
        try { Process.Start(new ProcessStartInfo(OutputPath) { UseShellExecute = true }); }
        catch (Exception ex)
        {
            HasError = true;
            Status = $"无法打开素材目录。{ex.Message}";
        }
    }

    internal async Task StopAsync()
    {
        _stopped = true;
        ImportCommand.Cancel();
        InspectCommand.Cancel();
        if (ImportCommand.ExecutionTask is { } import) await import;
        if (InspectCommand.ExecutionTask is { } inspect) await inspect;
    }
}

using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using TractorTool.Contracts;
using TractorTool.Plugins.AiSubtitle.Processing;

namespace TractorTool.Plugins.AiSubtitle.ViewModels;

// Model transfer and subtitle work have independent cancellation and progress.
internal abstract partial class OperationViewModel(PluginContext context) : ObservableObject
{
    private CancellationTokenSource? _operation;
    private Task _active = Task.CompletedTask;
    private bool _stopped;

    [ObservableProperty, NotifyPropertyChangedFor(nameof(CanEdit))] private bool _isBusy;
    [ObservableProperty] private bool _indeterminate;
    [ObservableProperty] private double _percent;
    [ObservableProperty] private string _message = "";
    [ObservableProperty] private bool _isError;
    public bool CanEdit => !IsBusy && !_stopped;

    internal void Show(string message, bool error = false)
    {
        IsError = error;
        Message = message;
    }

    internal void ShowFailure(string operationName, Exception ex, string? message = null)
    {
        Show(message ?? ex.Message, error: true);
        // Keep paths, user text and provider details out of the persistent log.
        context.Log.Write(AppLogLevel.Error, context.PluginId,
            $"{operationName}失败（{ex.GetType().Name}），请在 AI 字幕中查看详情。");
    }

    [RelayCommand]
    private void Cancel() => _operation?.Cancel();

    protected Task RunAsync(string start, Func<IProgress<JobProgress>, CancellationToken, Task<string>> run,
        string cancelled = "已取消，保留了本次选择。", string? operationName = null)
    {
        if (!CanEdit) return Task.CompletedTask;
        return _active = ExecuteAsync();

        async Task ExecuteAsync()
        {
            using var operation = CancellationTokenSource.CreateLinkedTokenSource(context.ApplicationStopping);
            _operation = operation;
            IsBusy = true;
            Indeterminate = true;
            Percent = 0;
            Show(start);
            var activity = operationName ?? start.TrimEnd('…');
            var progress = new Progress<JobProgress>(value =>
            {
                if (_operation != operation) return;
                Indeterminate = value.Percent is null;
                Percent = value.Percent ?? 0;
                Message = value.Detail is null ? value.Stage : $"{value.Stage}  ·  {value.Detail}";
            });
            try
            {
                Show(await run(progress, operation.Token));
                if (operationName is not null)
                    context.Log.Write(AppLogLevel.Info, context.PluginId, $"{operationName}完成。");
            }
            catch (JobProgress.ReportedTaskException ex)
            {
                Show(ex.Cancelled ? cancelled : ex.Message, error: !ex.Cancelled);
            }
            catch (SubtitleJob.InstallationDeclinedException)
            {
                Show("已取消依赖安装，需要时可重新准备环境。");
                context.Log.Write(AppLogLevel.Info, context.PluginId, "已取消依赖安装。");
            }
            catch (OperationCanceledException) when (operation.IsCancellationRequested)
            {
                Show(cancelled);
                context.Log.Write(AppLogLevel.Info, context.PluginId, $"{activity}已取消。");
            }
            catch (Exception ex) { ShowFailure(activity, ex); }
            finally
            {
                _operation = null;
                IsBusy = false;
            }
        }
    }

    internal Task StopOperationAsync()
    {
        _stopped = true;
        OnPropertyChanged(nameof(CanEdit));
        Cancel();
        return _active;
    }
}

using Avalonia.Controls.ApplicationLifetimes;
using TractorTool.Contracts.Tasks;
using TractorTool.Views;

namespace TractorTool;

public partial class App
{
    private bool _confirmingExit;
    private CancellationTokenSource? _exitConfirmation;
    private Task? _exitOperation;
    private Task? _shutdown;
    private bool _shutdownFinished;

    private Task EndWindowsSession()
    {
        if (_exitOperation is not null) return _exitOperation;
        if (_startup is not null && _desktop?.MainWindow is MainWindow window)
        {
            _exiting = true;
            var cancellation = StartShutdownStep(() => { CancelStartup(window); return Task.CompletedTask; });
            var surface = StartShutdownStep(() => { window.BeginShutdown(); return Task.CompletedTask; });
            return Task.WhenAll(cancellation, surface, _startupOperation ?? Task.CompletedTask);
        }
        return ExitCoreAsync(systemExit: true);
    }

    private Task ExitAsync() => ExitCoreAsync(systemExit: false);
    private async Task ExitCoreAsync(bool systemExit)
    {
        if (_exiting) { await (_exitOperation ?? Task.CompletedTask); return; }
        if (systemExit)
        {
            try { _exitConfirmation?.Cancel(); }
            catch (Exception ex) { WriteHostLog("取消退出确认失败，继续停止服务。", ex); }
        }
        else
        {
            if (_confirmingExit) return;
            _confirmingExit = true;
            using var confirmation = new CancellationTokenSource();
            _exitConfirmation = confirmation;
            try
            {
                if (_tasks?.HasActive == true && _desktop?.MainWindow is MainWindow owner &&
                    !await owner.ConfirmExitAsync(_tasks.Snapshot.Count(t => t.State is BackgroundTaskState.Queued or BackgroundTaskState.Running or BackgroundTaskState.Cancelling), confirmation.Token)) return;
            }
            catch (OperationCanceledException) { return; }
            catch (Exception ex) { WriteHostLog("退出确认失败，保持运行。", ex); return; }
            finally { _confirmingExit = false; _exitConfirmation = null; }
        }
        if (_exiting) { await (_exitOperation ?? Task.CompletedTask); return; }
        _exiting = true;
        // Publish completion before invoking any component that may re-enter exit.
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _exitOperation = completion.Task;
        Task? stopping = null;
        try
        {
            var surface = StartShutdownStep(() =>
            {
                if (_desktop?.MainWindow is MainWindow window) window.BeginShutdown();
                return Task.CompletedTask;
            });
            WriteHostLog("退出：等待设置保存并停止任务、插件和常驻服务。");
            stopping = Task.WhenAll(surface, StopServicesAsync());
            await stopping.WaitAsync(TimeSpan.FromSeconds(10));
        }
        catch (Exception ex) { WriteHostLog("退出清理失败或超时", stopping?.Exception ?? ex); }
        finally
        {
            try { FinishShutdown(_desktop, _ready ? 0 : 1); }
            finally { completion.TrySetResult(); }
        }
    }

    private Task StopServicesAsync()
    {
        if (_shutdown is not null) return _shutdown;
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _shutdown = completion.Task;
        _ = CompleteAsync();
        return _shutdown;

        async Task CompleteAsync()
        {
            Task? stopping = null;
            try
            {
                // Start every component even if an earlier synchronous cleanup prefix throws.
                stopping = Task.WhenAll(
                    StartShutdownStep(() => _vm?.BeginShutdown() ?? Task.CompletedTask),
                    StartShutdownStep(() => _tasks?.BeginShutdownAsync() ?? Task.CompletedTask),
                    StartShutdownStep(() => _plugins?.DisposeAsync().AsTask() ?? Task.CompletedTask),
                    StopPackagesAsync());
                await stopping;
                completion.TrySetResult();
            }
            catch (Exception ex) { completion.TrySetException(stopping?.Exception ?? ex); }
        }
    }

    private async Task StopServicesBoundedAsync()
    {
        try { await StopServicesAsync().WaitAsync(TimeSpan.FromSeconds(10)); }
        catch (Exception ex) { WriteHostLog("启动结束后的服务清理失败或超时", ex); }
    }

    private static Task StartShutdownStep(Func<Task> stop)
    {
        try { return stop(); }
        catch (Exception ex) { return Task.FromException(ex); }
    }

    private void FinishShutdown(IClassicDesktopStyleApplicationLifetime? desktop, int exitCode)
    {
        if (_shutdownFinished) return;
        _shutdownFinished = true;
        try { DisposeShellResource(() => _tray?.Dispose()); }
        finally { desktop?.Shutdown(exitCode); }
    }

    private void DisposeShellResource(Action dispose)
    {
        try { dispose(); }
        catch (Exception ex) { WriteHostLog("窗口资源释放失败", ex); }
    }

    private void WriteHostLog(string message, Exception? error = null)
    {
        try { _log?.Write("Host", message, error); }
        catch (Exception ex) { System.Diagnostics.Trace.TraceError("{0}: {1}; 日志写入失败: {2}", message, error, ex); }
    }

    private async Task StopPackagesAsync()
    {
        var packages = StartShutdownStep(() => _packages?.DisposeAsync().AsTask() ?? Task.CompletedTask);
        var processes = StartShutdownStep(() => _packageProcesses?.DisposeAsync().AsTask() ?? Task.CompletedTask);
        var stopping = Task.WhenAll(packages, processes);
        try { await stopping; }
        catch when (stopping.Exception is { } failure) { throw failure; }
        finally { _packageHttp?.Dispose(); }
    }
}

using TractorTool.Contracts.Tasks;

namespace TractorTool.Plugins.AiSubtitle.Processing;

internal readonly record struct JobProgress(string Stage, double? Percent = null, string? Detail = null)
{
    // A returned snapshot already has a host log entry. Queue and preflight failures do not.
    internal sealed class ReportedTaskException(BackgroundTaskSnapshot task, string? localError)
        : Exception(localError ?? task.Error ?? $"{task.Title}未完成，请重试。")
    {
        internal bool Cancelled { get; } = task.State == BackgroundTaskState.Cancelled;
    }

    internal static async Task<string> RunAsync(IBackgroundTaskService tasks, string title,
        IProgress<JobProgress> local, Func<IProgress<JobProgress>, CancellationToken, Task<string>> execute,
        CancellationToken token)
    {
        using var task = await tasks.QueueAsync(new(Guid.NewGuid(), title), token);
        string? localError = null;
        var final = await task.RunAsync(async (host, ct) =>
        {
            try { return await execute(new Reporter(host, local), ct); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Only the page gets the full I/O message. The host persists even inner exceptions.
                localError = ex.Message;
                throw new InvalidOperationException($"{title}读写失败（{ex.GetType().Name}），请在 AI 字幕中查看详情。");
            }
        });
        if (final.State != BackgroundTaskState.Succeeded) throw new ReportedTaskException(final, localError);
        return final.Result ?? "已完成。";
    }

    private sealed class Reporter(IProgress<BackgroundTaskProgress> host, IProgress<JobProgress> local)
        : IProgress<JobProgress>
    {
        public void Report(JobProgress progress)
        {
            // Keep changing counts out of host log messages.
            host.Report(new(progress.Percent, progress.Stage));
            local.Report(progress);
        }
    }
}

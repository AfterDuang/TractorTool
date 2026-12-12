using TractorTool.Contracts;
using TractorTool.Contracts.Tasks;
using TractorTool.Core.Storage;

namespace TractorTool.Core.Tasks;

/// <summary>Finite task summaries and cancellation. Execution and ordering remain the caller's responsibility.</summary>
public sealed class BackgroundTaskService
{
    private readonly object _sync = new();
    private readonly SemaphoreSlim _writes = new(1, 1);
    private readonly JsonFileStore<TaskHistory> _store;
    private readonly IAppLog _log;
    private readonly Dictionary<Guid, Entry> _entries = [];
    private readonly Task _initialization;
    private bool _loaded;
    private bool _closed;
    private Task? _shutdown;
    private string? _persistenceError;

    public BackgroundTaskService(string storePath, IAppLog log)
    {
        _log = log;
        _store = new(storePath, TaskHistory.Validate);
        _initialization = Task.Run(Initialize);
    }

    public event EventHandler? Changed;
    public IReadOnlyList<BackgroundTaskSnapshot> Snapshot
    {
        // Pending submissions participate in shutdown, but are not public until their batch is durable.
        get { lock (_sync) return _entries.Values.Where(e => e.Ready).Select(e => e.Value).OrderByDescending(s => s.CreatedAt).ToArray(); }
    }
    public int ActiveCount { get { lock (_sync) return _entries.Values.Count(e => Active(e.Value.State)); } }
    public bool HasActive => ActiveCount != 0;
    public string? PersistenceError { get { lock (_sync) return _persistenceError; } }

    public BackgroundTaskScope CreateScope(string pluginId, CancellationToken stoppingToken = default)
    {
        AppPaths.ValidateId(pluginId);
        lock (_sync) ObjectDisposedException.ThrowIf(_closed, this);
        return new(this, pluginId, stoppingToken);
    }

    public void Cancel(Guid id)
    {
        Entry? entry;
        lock (_sync) _entries.TryGetValue(id, out entry);
        if (entry is not null) Cancel(entry);
    }

    public Task BeginShutdownAsync()
    {
        lock (_sync)
        {
            if (_shutdown is not null) return _shutdown;
            _closed = true;
            return _shutdown = Task.Run(async () =>
            {
                await _initialization;
                Entry[] entries;
                lock (_sync) entries = _entries.Values.Where(e => e.Owner is not null).ToArray();
                foreach (var entry in entries) Cancel(entry);
                await Task.WhenAll(entries.Select(e => e.Completion.Task));
                await FlushAsync();
            });
        }
    }

    public async Task FlushAsync()
    {
        // Even after startup, keep synchronous storage and logging off the caller's UI thread.
        await _initialization.ConfigureAwait(ConfigureAwaitOptions.ForceYielding);
        await _writes.WaitAsync();
        try { EnsureLoaded(); Save(); }
        finally { _writes.Release(); Notify(); }
    }

    private void Initialize()
    {
        try { EnsureLoaded(); }
        catch (Exception ex) { ReportPersistence(ex); }
        finally { Notify(); }
    }

    // An invalid file stays untouched. Retrying after repair reloads it before allowing new work.
    private void EnsureLoaded()
    {
        if (_loaded) return;
        TaskHistory history;
        try { history = _store.Load(); }
        catch (Exception ex) { ReportPersistence(ex); throw; }
        lock (_sync)
        {
            foreach (var saved in history.Tasks)
            {
                var value = Active(saved.State) ? saved with
                {
                    State = BackgroundTaskState.Interrupted, Message = "上次运行中断，未自动重试。",
                    FinishedAt = DateTimeOffset.UtcNow
                } : saved;
                var entry = new Entry(this, null, value) { Ready = true };
                entry.Completion.TrySetResult(value);
                entry.DisposeResources();
                _entries.Add(value.Id, entry);
            }
            _loaded = true;
            TrimHistory();
        }
        var interrupted = history.Tasks.Count(s => Active(s.State));
        if (interrupted > 0)
        {
            Save();
            WriteLog($"上次运行有 {interrupted} 个任务中断；已保留摘要，请返回工具重新提交。", level: AppLogLevel.Warning);
        }
        else ClearPersistenceError();
    }

    internal async Task<IReadOnlyList<IBackgroundTask>> QueueBatchAsync(BackgroundTaskScope owner, IReadOnlyList<BackgroundTaskRequest> requests,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(requests);
        var batch = requests.ToArray();
        if (batch.Length == 0 || batch.Any(request => request is null || request.BatchId == Guid.Empty ||
            string.IsNullOrWhiteSpace(request.Title) || request.Title.Length > 512) || batch.Any(request => request.BatchId != batch[0].BatchId))
            throw new ArgumentException("批次不能为空，须使用同一批次标识与不超过 512 字符的任务名称。", nameof(requests));
        cancellationToken.ThrowIfCancellationRequested();
        await _initialization.ConfigureAwait(ConfigureAwaitOptions.ForceYielding);
        await _writes.WaitAsync(cancellationToken);
        try
        {
            EnsureLoaded();
            Entry[] entries;
            lock (_sync)
            {
                ObjectDisposedException.ThrowIf(_closed || owner.Closed, owner);
                cancellationToken.ThrowIfCancellationRequested();
                entries = batch.Select(request => new Entry(this, owner,
                    new(Guid.NewGuid(), owner.PluginId, request.BatchId, request.Title,
                        BackgroundTaskState.Queued, null, "等待执行", null, null, DateTimeOffset.UtcNow, null))).ToArray();
                foreach (var entry in entries) _entries.Add(entry.Id, entry);
            }
            try { Save(); }
            catch
            {
                lock (_sync)
                    foreach (var entry in entries)
                    {
                        _entries.Remove(entry.Id);
                        entry.Value = entry.Value with { State = BackgroundTaskState.Failed, Message = "任务记录保存失败", FinishedAt = DateTimeOffset.UtcNow };
                        // Cancellation may already be finishing this entry. All paths share cleanup,
                        // which resumes only after this submission releases the write gate.
                        entry.Finishing ??= Task.Run(() => FinishAsync(entry));
                    }
                throw;
            }
            // Registration may synchronously cancel; the callback only schedules asynchronous persistence.
            foreach (var entry in entries) entry.CallerCancellation = cancellationToken.Register(entry.Cancel);
            bool stopped;
            lock (_sync)
            {
                foreach (var entry in entries) entry.Ready = true;
                stopped = owner.Closed || _closed;
            }
            if (stopped) foreach (var entry in entries) entry.Cancel();
            foreach (var entry in entries) WriteLog($"{entry.Value.PluginId} · {entry.Value.Title}：已加入任务，批次 {entry.Value.BatchId:N}。");
            return entries;
        }
        finally { _writes.Release(); Notify(); }
    }

    internal async Task StopScopeAsync(BackgroundTaskScope owner)
    {
        Entry[] entries;
        lock (_sync)
        {
            owner.Closed = true;
            entries = _entries.Values.Where(e => ReferenceEquals(e.Owner, owner)).ToArray();
        }
        foreach (var entry in entries) Cancel(entry);
        await Task.WhenAll(entries.Select(e => e.Completion.Task));
    }

    private void Cancel(Entry entry)
    {
        lock (_sync)
        {
            if (!Active(entry.Value.State) || entry.Value.State == BackgroundTaskState.Cancelling) return;
            var queued = entry.Value.State == BackgroundTaskState.Queued;
            entry.Value = entry.Value with
            {
                State = queued ? BackgroundTaskState.Cancelled : BackgroundTaskState.Cancelling,
                Message = queued ? "已取消" : "正在取消", FinishedAt = queued ? DateTimeOffset.UtcNow : null
            };
            entry.Cancellation = Task.Run(async () =>
            {
                var cancellation = entry.Stop.CancelAsync();
                WriteLog($"{entry.Value.PluginId} · {entry.Value.Title}：已收到取消请求。");
                try { await cancellation; }
                catch (Exception ex) { WriteLog("任务取消回调失败", ex, source: entry.Value.PluginId); }
            });
            if (queued) entry.Finishing ??= Task.Run(() => FinishAsync(entry));
            else _ = Task.Run(PersistObservedAsync);
        }
        Notify();
    }

    private Task<BackgroundTaskSnapshot> RunAsync(Entry entry,
        Func<IProgress<BackgroundTaskProgress>, CancellationToken, Task<string?>> execute)
    {
        ArgumentNullException.ThrowIfNull(execute);
        lock (_sync)
        {
            if (!entry.Ready) throw new InvalidOperationException("任务记录尚未提交。");
            if (!Active(entry.Value.State) || _closed || entry.Owner!.Closed) return entry.Completion.Task;
            if (entry.Started) throw new InvalidOperationException("同一任务只能执行一次。");
            entry.Started = true;
            // Run on the thread pool so neither a callback nor persistence blocks the UI.
            _ = Task.Run(() => RunCoreAsync(entry, execute));
            return entry.Completion.Task;
        }
    }

    private async Task RunCoreAsync(Entry entry, Func<IProgress<BackgroundTaskProgress>, CancellationToken, Task<string?>> execute)
    {
        try
        {
            await _writes.WaitAsync();
            try
            {
                lock (_sync)
                {
                    if (entry.Value.State != BackgroundTaskState.Queued) return;
                    if (_closed || entry.Owner!.Closed)
                    {
                        MarkCancelled(entry);
                        return;
                    }
                    entry.Value = entry.Value with { State = BackgroundTaskState.Running, Message = "正在执行" };
                }
                // A running summary must also be durable before invoking plugin code.
                Save();
            }
            finally { _writes.Release(); Notify(); }
            lock (_sync)
                if (_closed || entry.Owner!.Closed || entry.Value.State == BackgroundTaskState.Cancelling || entry.Stop.IsCancellationRequested)
                {
                    MarkCancelled(entry);
                    return;
                }
            WriteLog($"{entry.Value.PluginId} · {entry.Value.Title}：开始执行。");
            var execution = execute(new DirectProgress(p => ReportProgress(entry, p)), entry.Stop.Token);
            await ((Task)execution).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            if (execution.IsCanceled && (entry.Stop.IsCancellationRequested || entry.Value.State == BackgroundTaskState.Cancelling))
            {
                lock (_sync) MarkCancelled(entry);
                return;
            }
            var result = await execution.ConfigureAwait(false);
            lock (_sync)
                entry.Value = entry.Value with
                {
                    State = BackgroundTaskState.Succeeded, Percent = 100, Message = "已完成",
                    Result = Limit(result), FinishedAt = DateTimeOffset.UtcNow
                };
        }
        catch (OperationCanceledException) when (entry.Stop.IsCancellationRequested || entry.Value.State == BackgroundTaskState.Cancelling)
        {
            lock (_sync) MarkCancelled(entry);
        }
        catch (Exception ex)
        {
            lock (_sync) entry.Value = entry.Value with { State = BackgroundTaskState.Failed, Message = "执行失败", Error = Limit(ex.GetBaseException().Message), FinishedAt = DateTimeOffset.UtcNow };
            entry.Failure = ex;
        }
        finally
        {
            Task finishing;
            lock (_sync) finishing = entry.Finishing ??= Task.Run(() => FinishAsync(entry));
            await finishing;
        }
    }

    private static void MarkCancelled(Entry entry) => entry.Value = entry.Value with
        { State = BackgroundTaskState.Cancelled, Message = "已取消", FinishedAt = DateTimeOffset.UtcNow };

    private void ReportProgress(Entry entry, BackgroundTaskProgress progress)
    {
        if (progress is null) return;
        string? milestone = null;
        lock (_sync)
        {
            if (entry.Value.State != BackgroundTaskState.Running) return;
            entry.Value = entry.Value with { Percent = progress.Percent is double p && double.IsFinite(p) ? Math.Clamp(p, 0, 100) : null, Message = Limit(progress.Message) ?? "" };
            // Persist meaningful stages and 10% milestones, never every frame/progress notification.
            var band = (int)(entry.Value.Percent ?? 0) / 10;
            if (entry.LastStage != entry.Value.Message || band > entry.LastProgressBand)
            {
                milestone = $"{entry.Value.PluginId} · {entry.Value.Title}：{entry.Value.Message}" +
                    (entry.Value.Percent is double percent ? $" · {percent:0}%" : "");
                entry.LastStage = entry.Value.Message;
                entry.LastProgressBand = band;
            }
        }
        if (milestone is not null) WriteLog(milestone);
        Notify(); // Progress is coalesced in memory, not written for each frame.
    }

    private async Task FinishAsync(Entry entry)
    {
        if (entry.Cancellation is not null) await entry.Cancellation;
        await PersistObservedAsync();
        WriteLog($"{entry.Value.PluginId} · {entry.Value.Title}：{entry.Value.Message}" +
            (entry.Value.Result is { } result ? $" · {result}" : ""), entry.Failure);
        entry.DisposeResources();
        lock (_sync) { entry.Completion.TrySetResult(entry.Value); TrimHistory(); }
        Notify();
    }

    private async Task PersistObservedAsync()
    {
        await _writes.WaitAsync();
        try { Save(); }
        catch (Exception ex) { ReportPersistence(ex); }
        finally { _writes.Release(); Notify(); }
    }

    private void Save()
    {
        TaskHistory history;
        lock (_sync)
        {
            // Do not remove handles until they finish cleanup; only the persisted summaries are bounded here.
            history = new() { Tasks = _entries.Values.Select(e => e.Value).Where(s => Active(s.State))
                .Concat(_entries.Values.Select(e => e.Value).Where(s => !Active(s.State)).OrderByDescending(s => s.FinishedAt).Take(100)).ToArray() };
        }
        try { _store.Save(history); ClearPersistenceError(); }
        catch (Exception ex) { ReportPersistence(ex); throw; }
    }

    private void TrimHistory()
    {
        var remove = _entries.Values.Where(e => !Active(e.Value.State) && (e.Owner is null || e.Completion.Task.IsCompleted))
            .OrderByDescending(e => e.Value.FinishedAt).Skip(100).Select(e => e.Id).ToArray();
        foreach (var id in remove) _entries.Remove(id);
    }

    // Diagnostic callbacks must not strand a durable task or interrupt its cancellation and cleanup.
    private void WriteLog(string message, Exception? error = null, AppLogLevel? level = null, string source = "Tasks")
    {
        try { _log.Write(level ?? (error is null ? AppLogLevel.Info : AppLogLevel.Error), source, message, error); }
        catch (Exception ex) { System.Diagnostics.Trace.TraceError("任务日志写入失败：{0}", ex); }
    }

    private void ReportPersistence(Exception error)
    {
        lock (_sync)
        {
            var message = error.GetBaseException().Message;
            if (_persistenceError == message) return;
            _persistenceError = message;
        }
        WriteLog("任务记录保存或读取失败；原文件保留，新任务必须成功记录后才能执行。", error);
    }
    private void ClearPersistenceError() { lock (_sync) _persistenceError = null; }
    private void Notify()
    {
        var listeners = Changed;
        if (listeners is null) return;
        foreach (EventHandler listener in listeners.GetInvocationList())
            try { listener(this, EventArgs.Empty); }
            catch (Exception ex) { WriteLog("任务状态订阅者失败", ex); }
    }

    private static bool Active(BackgroundTaskState state) => state is BackgroundTaskState.Queued or BackgroundTaskState.Running or BackgroundTaskState.Cancelling;
    private static string? Limit(string? value) => value is { Length: > 4096 } ? value[..4096] : value;

    private sealed class DirectProgress(Action<BackgroundTaskProgress> report) : IProgress<BackgroundTaskProgress>
    {
        public void Report(BackgroundTaskProgress value) => report(value);
    }

    private sealed class Entry(BackgroundTaskService service, BackgroundTaskScope? owner, BackgroundTaskSnapshot value) : IBackgroundTask
    {
        private int _resourcesDisposed;
        public Guid Id => Value.Id;
        public BackgroundTaskScope? Owner { get; } = owner;
        public BackgroundTaskSnapshot Value { get; set; } = value;
        public CancellationTokenSource Stop { get; } = new();
        public CancellationTokenRegistration CallerCancellation { get; set; }
        public TaskCompletionSource<BackgroundTaskSnapshot> Completion { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public Task? Cancellation { get; set; }
        public Task? Finishing { get; set; }
        public bool Ready { get; set; }
        public bool Started { get; set; }
        public Exception? Failure { get; set; }
        public string LastStage { get; set; } = "正在执行";
        public int LastProgressBand { get; set; }
        public void Cancel() => service.Cancel(this);
        public Task<BackgroundTaskSnapshot> RunAsync(Func<IProgress<BackgroundTaskProgress>, CancellationToken, Task<string?>> execute) => service.RunAsync(this, execute);
        public void Dispose() => Cancel();
        public void DisposeResources()
        {
            if (Interlocked.Exchange(ref _resourcesDisposed, 1) != 0) return;
            CallerCancellation.Dispose();
            Stop.Dispose();
        }
    }
}

public sealed class BackgroundTaskScope : IBackgroundTaskService, IDisposable
{
    private readonly BackgroundTaskService _service;
    private readonly CancellationTokenRegistration _stopping;
    internal string PluginId { get; }
    internal bool Closed { get; set; }
    internal BackgroundTaskScope(BackgroundTaskService service, string pluginId, CancellationToken stoppingToken)
    {
        _service = service;
        PluginId = pluginId;
        _stopping = stoppingToken.Register(Dispose);
    }
    public async Task<IBackgroundTask> QueueAsync(BackgroundTaskRequest request, CancellationToken cancellationToken = default) =>
        (await QueueBatchAsync([request], cancellationToken))[0];
    public Task<IReadOnlyList<IBackgroundTask>> QueueBatchAsync(IReadOnlyList<BackgroundTaskRequest> requests,
        CancellationToken cancellationToken = default) => _service.QueueBatchAsync(this, requests, cancellationToken);
    public Task BeginShutdownAsync() => _service.StopScopeAsync(this);
    public void Dispose()
    {
        // StopScopeAsync observes task completion itself; it does not throw for task failure.
        _ = BeginShutdownAsync();
        _stopping.Unregister();
    }
}

public sealed class TaskHistory : IVersionedSettings
{
    public int SchemaVersion { get; init; } = 1;
    public BackgroundTaskSnapshot[] Tasks { get; init; } = [];
    public static void Validate(TaskHistory history)
    {
        if (history.Tasks is null || history.Tasks.Any(s => s is null) || history.Tasks.Select(s => s.Id).Distinct().Count() != history.Tasks.Length)
            throw new InvalidDataException("任务摘要为空或标识重复；原文件已保留。");
        foreach (var task in history.Tasks)
        {
            AppPaths.ValidateId(task.PluginId);
            if (task.Id == Guid.Empty || task.BatchId == Guid.Empty || string.IsNullOrWhiteSpace(task.Title) || task.Title.Length > 512 ||
                !Enum.IsDefined(task.State) || task.Percent is double p && (!double.IsFinite(p) || p < 0 || p > 100) ||
                task.Message is null || task.Message.Length > 4096 || task.Result?.Length > 4096 || task.Error?.Length > 4096 ||
                task.CreatedAt == default ||
                (task.State is BackgroundTaskState.Queued or BackgroundTaskState.Running or BackgroundTaskState.Cancelling) != (task.FinishedAt is null))
                throw new InvalidDataException("任务摘要无效；原文件已保留。");
        }
    }
}

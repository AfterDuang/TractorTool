using TractorTool.Contracts;

namespace TractorTool.Core.Logging;

public sealed record LogEntry(long Id, DateTimeOffset Timestamp, AppLogLevel Level, string Source, string Message, string? Detail)
{
    public string LevelName => Level.ToString().ToUpperInvariant();
    public string Text => $"{Timestamp:O} [{LevelName}] [{Source}] {Message}" + (Detail is null ? "" : Environment.NewLine + Detail);
}

public sealed record LogSnapshot(IReadOnlyList<LogEntry> Entries, long UnreadErrors, string? WriteError);

public sealed class AppLog : IAppLog
{
    private readonly object _writeGate = new();
    private readonly object _stateGate = new();
    private readonly Queue<LogEntry> _recent = new();
    private readonly LogFileWriter _files;
    private long _sequence, _errors, _acknowledged;
    private string? _writeError;
    public string FilePath { get { lock (_writeGate) return _files.FilePath; } }
    public static string RetentionDescription => LogFileWriter.RetentionDescription;
    public string? WriteError { get { lock (_stateGate) return _writeError; } }
    public event Action? Changed;

    public AppLog(string directory) : this(directory, pruneFiles: true) { }

    /// <summary>Defer retention while a failed migration still depends on the original file inventory.</summary>
    public AppLog(string directory, bool pruneFiles)
    {
        _files = new LogFileWriter(directory, pruneFiles);
    }

    public void Write(string source, string message, Exception? error = null) =>
        Write(error is null ? AppLogLevel.Info : AppLogLevel.Error, source, message, error);

    public void Write(AppLogLevel level, string source, string message, Exception? error = null)
    {
        if (!Enum.IsDefined(level)) throw new ArgumentOutOfRangeException(nameof(level));
        var detail = error?.ToString();
        // Serialize writers in file order, but keep snapshots and acknowledgements independent of disk I/O.
        lock (_writeGate)
        {
            var entry = Create(level, source, message, detail);
            LogEntry? notice = null;
            string? failure = null;
            try
            {
                if (_files.Write(entry.Text, entry.Timestamp) is { } warning)
                {
                    notice = Create(AppLogLevel.Warning, "Logging", "旧日志清理未完成，磁盘保留上限暂无法保证；下次滚动文件或日期变化时重试。", warning);
                    _files.Write(notice.Text, notice.Timestamp);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { failure = ex.Message; }
            lock (_stateGate)
            {
                Append(entry);
                if (notice is not null) Append(notice);
                if (failure is not null && _writeError != failure)
                    Append(Create(AppLogLevel.Error, "Logging", "日志文件写入失败；当前记录暂存于内存。", failure));
                _writeError = failure;
            }
        }
        Notify();
    }

    private LogEntry Create(AppLogLevel level, string source, string message, string? detail) =>
        new(++_sequence, DateTimeOffset.Now, level, source, message, detail);

    private void Append(LogEntry entry)
    {
        _recent.Enqueue(entry);
        while (_recent.Count > 300) _recent.Dequeue();
        if (entry.Level == AppLogLevel.Error) _errors++;
    }

    public LogSnapshot Snapshot()
    {
        lock (_stateGate) return new(_recent.ToArray(), _errors - _acknowledged, _writeError);
    }

    // Acknowledge everything collected so far, including hidden or paused records.
    public void AcknowledgeErrors()
    {
        lock (_stateGate) _acknowledged = _errors;
        Notify();
    }

    public string ReadRecent() => string.Join(Environment.NewLine, Snapshot().Entries.Select(e => e.Text));

    private void Notify()
    {
        foreach (Action handler in Changed?.GetInvocationList() ?? [])
            try { handler(); }
            catch { /* A display subscriber cannot break logging or the operation being recorded. */ }
    }
}

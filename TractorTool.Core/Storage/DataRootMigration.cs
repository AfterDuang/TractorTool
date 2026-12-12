using TractorTool.Core.Plugins;
using TractorTool.Core.Packages.Python;
using TractorTool.Core.Packages.Node;

namespace TractorTool.Core.Storage;

public sealed record DataMigrationRequest(string Id, string Source, string Target, string AppRoot, string? Error = null)
{
    public static void Validate(DataMigrationRequest value)
    {
        if (!Guid.TryParseExact(value.Id, "N", out _)) throw new InvalidDataException("迁移记录标识无效，原记录保留。");
        _ = AppPaths.Absolute(value.Source); _ = AppPaths.Absolute(value.Target); _ = AppPaths.Absolute(value.AppRoot);
        if (Path.GetDirectoryName(value.Source) is null || Path.GetDirectoryName(value.Target) is null)
            throw new InvalidDataException("迁移目录不能是卷根目录。");
        if (AppPaths.Contains(value.Source, value.Target) || AppPaths.Contains(value.Target, value.Source))
            throw new InvalidDataException("迁移目录不能相同或互相包含。");
    }
}
public sealed record DataMigrationResult(AppPaths Paths, InstanceLease? TargetLease, string? Error = null, string? Warning = null);

// A startup transaction, not a live path switch. The caller holds the bootstrap/source leases
// and installation manager, and must not start services until this method has returned.
public sealed class DataRootMigration(AppPaths paths,
    Func<string, PythonMigrationEnvironment, CancellationToken, Task>? rebuildPythonEnvironment = null,
    Func<string, NodeMigrationEnvironment, CancellationToken, Task>? rebuildNodeEnvironment = null)
{
    private readonly LanguageEnvironmentDataMigration _environments = new(rebuildPythonEnvironment, rebuildNodeEnvironment);
    private readonly object _gate = new();
    private readonly JsonFileStore<BootstrapSettings> _store = new(paths.BootstrapFile, BootstrapSettings.Validate);
    public BootstrapSettings Snapshot { get { lock (_gate) return _store.Load(); } }

    public string? Queue(string target, PluginManager manager)
    {
        lock (_gate)
        {
            var state = _store.Load();
            if (state.Migration is not null) return "已有迁移请求，请先完成或取消。";
            if (!DataDirectories.Same(state.DataRoot ?? paths.BootstrapRoot, paths.DataRoot)) return "数据目录已变化，请重新启动后操作。";
            if (manager.DataMigrationBlockReason is { } blocked) return blocked;
            var request = new DataMigrationRequest(Guid.NewGuid().ToString("N"), paths.DataRoot, AppPaths.Absolute(target), paths.AppRoot);
            if (PathIssue(request) is { } issue) return issue;
            if (MigrationTarget.ContentIssue(request.Target) is { } occupied) return occupied;
            Save(state with { Migration = request });
            return null;
        }
    }

    public void Retry()
    {
        lock (_gate)
        {
            var state = _store.Load();
            if (state.Migration is { } request) Save(state with { Migration = request with { Error = null } });
        }
    }

    public void Cancel()
    {
        lock (_gate)
        {
            var state = _store.Load();
            if (state.Migration is not { } request) return;
            if (DataDirectories.Same(state.DataRoot ?? paths.BootstrapRoot, request.Target))
                throw new InvalidOperationException("数据目录已切换，需重启完成收尾，不能再取消。");
            // Partial target files are retained. Never recursively delete a user-selected directory.
            Save(state with { Migration = null });
        }
    }

    public DataMigrationResult ApplyAtStartup(PluginManager manager, IProgress<string>? progress, CancellationToken token)
    {
        lock (_gate)
        {
            var state = _store.Load();
            if (state.Migration is not { } request) return new(paths, null);
            var committed = DataDirectories.Same(state.DataRoot ?? paths.BootstrapRoot, request.Target);
            if (!committed && request.Error is not null) return new(paths, null, request.Error);
            if (!DataDirectories.Same(paths.DataRoot, committed ? request.Target : request.Source))
                throw new InvalidDataException("启动指针与迁移记录不一致，未更改任何数据。");
            InstanceLease? targetLease = null;
            InstanceLease? cleanupLease = null;
            try
            {
                DataMigrationRequest.Validate(request);
                if (PathIssue(request, checkSource: !committed) is { } issue) throw new InvalidDataException(issue);
                if (manager.DataMigrationBlockReason is { } blocked) throw new InvalidOperationException(blocked);
                if (!committed)
                {
                    token.ThrowIfCancellationRequested();
                    MigrationTarget.CheckBeforeLease(request);
                    targetLease = new InstanceLease(request.Target);
                    var marker = MigrationTarget.Open(request, paths.BootstrapRoot, create: true);
                    NodeCacheStorage.PrepareForDataRemoval(request.Source, token);
                    if (!marker.HasRebuilds)
                    {
                        marker = LanguageEnvironmentDataMigration.PlanRebuilds(request, marker, token);
                        marker = MigrationFiles.CopyAndVerify(request, marker, progress, token);
                        // Persist the verified copy baseline before changing any generated file.
                        if (marker.HasRebuilds) marker.Save(request);
                    }
                    if (marker.HasRebuilds)
                        marker = _environments.Rebuild(request, marker, progress, token);
                    progress?.Report("正在校验插件回退快照…");
                    manager.ValidateDataRootMigration(request.Source, new AppPaths(paths.AppRoot, paths.BootstrapRoot, request.Target), token);
                    token.ThrowIfCancellationRequested();
                    marker.Save(request);
                    token.ThrowIfCancellationRequested();
                    var switched = state with { DataRoot = request.Target, PreviousDataRoot = request.Source };
                    Save(switched); // Commit point: all copied files verified; cleanup remains restartable.
                    state = switched;
                    committed = true;
                }
                else
                {
                    var marker = MigrationTarget.Open(request, paths.BootstrapRoot, create: false);
                    if (marker.Cleanup is not null && !DataDirectories.Same(request.Source, paths.BootstrapRoot) && DataDirectories.Exists(request.Source))
                        cleanupLease = new InstanceLease(request.Source, createDirectory: false);
                }
                progress?.Report("正在完成插件回退记录…");
                var next = new AppPaths(paths.AppRoot, paths.BootstrapRoot, request.Target);
                // Idempotent finalization. A crash here retains the request with the new pointer;
                // the next startup completes it before any plugin can write to either copy.
                var committedMarker = MigrationTarget.Open(request, paths.BootstrapRoot, create: false);
                var sourceFiles = committedMarker.Cleanup?.Where(e => !e.IsDirectory).Select(e => e.Relative)
                    .ToHashSet(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
                manager.CompleteDataRootMigration(request.Source, next, sourceFiles, token);
                token.ThrowIfCancellationRequested();
                var warning = MigrationSourceCleanup.Clean(request, committedMarker, manager, progress, token);
                Save(state with { Migration = null });
                return new(next, targetLease, Warning: warning);
            }
            catch (Exception ex)
            {
                targetLease?.Dispose();
                // A store failure must never roll back a pointer that reached disk. If reading
                // the pointer also fails, stop startup rather than write through an unknown root.
                committed |= DataDirectories.Same(_store.Load().DataRoot ?? paths.BootstrapRoot, request.Target);
                if (ex is OperationCanceledException && token.IsCancellationRequested) throw;
                if (committed) throw new IOException("数据已复制并切换，迁移收尾尚未完成；请解决以下问题后重启。未清理的旧数据已保留。\n" + ex.Message, ex);
                var error = "迁移未完成，继续使用原目录：" + ex.Message;
                Save(state with { Migration = request with { Error = error } });
                return new(paths, null, error);
            }
            finally { cleanupLease?.Dispose(); }
        }
    }

    private void Save(BootstrapSettings settings)
    {
        DataDirectories.CheckPath(paths.BootstrapFile); DataDirectories.CheckPath(paths.BootstrapFile + ".bak");
        _store.Save(settings);
    }

    private string? PathIssue(DataMigrationRequest request, bool checkSource = true)
    {
        if (!DataDirectories.Same(request.AppRoot, paths.AppRoot)) return "请从安排迁移时的软件位置完成迁移。";
        _ = new AppPaths(paths.AppRoot, paths.BootstrapRoot, request.Source);
        if (Path.GetDirectoryName(request.Target) is null) return "请选择专用子目录，不能使用磁盘根目录。";
        if (AppPaths.Contains(request.Source, request.Target) || AppPaths.Contains(request.Target, request.Source))
            return "迁移目录不能相同或互相包含。";
        if (AppPaths.Contains(paths.PluginRoot, request.Target) || AppPaths.Contains(request.Target, paths.PluginRoot))
            return "数据目录不能与软件 Plugins 目录互相包含。";
        if (AppPaths.Contains(paths.BootstrapRoot, request.Target) || AppPaths.Contains(request.Target, paths.BootstrapRoot))
            return "目标不能与固定启动配置目录重叠，请选择新的专用目录。";
        if (new Uri(request.Target).IsUnc || OperatingSystem.IsWindows() &&
            new DriveInfo(Path.GetPathRoot(request.Target)!).DriveType is DriveType.Network or DriveType.Unknown or DriveType.NoRootDirectory)
            return "首版迁移仅支持本机磁盘，请选择可用的本地目录。";
        if (checkSource) DataDirectories.CheckPath(request.Source);
        DataDirectories.CheckPath(request.Target); DataDirectories.CheckPath(paths.BootstrapFile);
        return null;
    }
}

using TractorTool.Core.Storage;

namespace TractorTool.Core.Plugins;

/// <summary>One installation owner; all mutations are serialized and no loaded version is overwritten.</summary>
public sealed partial class PluginManager : IDisposable
{
    private AppPaths _paths;
    private readonly JsonFileStore<PluginManagementState> _store;
    private readonly FileStream _lease;
    private readonly object _gate = new();
    private readonly PluginInstallation _installation;
    private PluginManagementState _state;
    private bool _disposed;
    public IReadOnlyList<ManagedPlugin> Snapshot { get { lock (_gate) return _state.Plugins.ToArray(); } }
    public IReadOnlyList<RetainedPluginRemoval> RetainedRemovals { get { lock (_gate) return _state.RetainedRemovals.ToArray(); } }
    public string StateNotificationError { get; private set; } = "";
    public string? DataMigrationBlockReason
    {
        get { lock (_gate) return _state.Plugins.Any(p => p.Pending is not null || p.AwaitingLoad)
            ? "请先完成插件的待重启变更或处理加载失败，再迁移数据目录。" : null; }
    }
    // Invalidate dependency cleanup before committing a new selection; rebuild before returning.
    internal event Action? StateChanging;
    internal event Action? StateChanged;
    internal void ReadState(Action<IReadOnlyList<ManagedPlugin>> read)
    { lock (_gate) read(_state.Plugins); }

    public PluginManager(AppPaths paths, HostCompatibility compatibility)
    {
        _paths = paths;
        _installation = new(paths.PluginRoot, compatibility);
        _lease = _installation.AcquireLease();
        try
        {
            var statePath = PluginFiles.Under(_installation.ManagementRoot, "state.json");
            if (!PluginFiles.PathPresent(statePath) && PluginFiles.PathPresent(PluginFiles.Under(_installation.ManagementRoot, "state.json.bak")))
                throw new InvalidDataException("插件管理主记录丢失，但备份仍存在。请通过插件页“打开目录”或资源管理器按下方路径定位 .management，先退出软件并备份该文件夹。" +
                    "备份可能早于最近的变更；仅在确认与当前插件启停、活动版本及待处理变更一致时，恢复为主记录并重新启动。无法确认时请保留现场，不会自动恢复。" +
                    $"\n主记录：{statePath}\n备份：{statePath}.bak");
            _store = new(statePath, PluginManagementState.Validate);
            _state = _store.Load();
        }
        catch { _lease.Dispose(); throw; }
    }

    // Called only at startup, before PluginHost discovery or any plugin DLL is loaded.
    internal void ValidateDataRootMigration(string source, AppPaths target, CancellationToken token) => RebindDataRoot(source, target, false, null, token);
    internal void CompleteDataRootMigration(string source, AppPaths target, IReadOnlySet<string>? sourceFiles, CancellationToken token) =>
        RebindDataRoot(source, target, true, sourceFiles, token);

    internal bool IsReboundRecoveryMetadata(string source, string target, string relative)
    {
        lock (_gate)
        {
            Check();
            return PluginRecoverySnapshots.IsReboundMetadata(_state.Plugins, source, target, relative);
        }
    }

    // The caller has confirmed this root is missing, before starting any plugin or data writer.
    public void DiscardDataRootState(string dataRoot)
    {
        lock (_gate)
        {
            Check();
            dataRoot = AppPaths.Absolute(dataRoot);
            var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
            foreach (var item in _state.Plugins.ToArray())
            {
                var recovery = item.Recovery is { } saved && string.Equals(AppPaths.Absolute(saved.DataRoot), dataRoot, comparison);
                var pending = item.Pending is { } request &&
                    (string.Equals(AppPaths.Absolute(request.DataRoot), dataRoot, comparison) ||
                     recovery && request.Kind == PluginChangeKind.Rollback);
                if (!pending && !recovery) continue;
                if (pending && item.Pending?.Kind == PluginChangeKind.Activate)
                    _installation.CleanPendingActivation(item);
                // Code cleanup may already have moved files to trash; data reset must not cancel its retry.
                var cleanup = pending && item.Pending!.Kind is PluginChangeKind.Uninstall or PluginChangeKind.CleanHistory;
                Save(item with
                {
                    Pending = pending && !cleanup ? null : item.Pending,
                    Recovery = recovery ? null : item.Recovery,
                    AwaitingLoad = false,
                    Error = cleanup ? item.Error : ""
                });
            }
        }
    }

    private void RebindDataRoot(string source, AppPaths target, bool commit, IReadOnlySet<string>? sourceFiles, CancellationToken token)
    {
        lock (_gate)
        {
            Check();
            token.ThrowIfCancellationRequested();
            if (DataMigrationBlockReason is { } blocked) throw new InvalidOperationException(blocked);
            if (target.AppRoot != _paths.AppRoot || target.BootstrapRoot != _paths.BootstrapRoot)
                throw new InvalidDataException("迁移不能更换软件或启动配置位置。");
            var next = PluginRecoverySnapshots.Rebind(_state.Plugins, source, target.DataRoot, commit, sourceFiles, token);
            token.ThrowIfCancellationRequested();
            if (!commit) return;
            if (!next.SequenceEqual(_state.Plugins))
            {
                var state = _state with { Plugins = next };
                CheckStatePaths();
                _store.Save(state);
                _state = state;
            }
            _paths = target;
        }
    }

    // Called only at startup, before PluginHost discovery or any plugin DLL is loaded.
    public void ApplyPending()
    {
        lock (_gate)
        {
            Check();
            foreach (var entry in _state.Plugins.ToArray())
            {
                if (entry.Pending is null) continue;
                try
                {
                    var next = Apply(entry);
                    Save(next with { Pending = null, Error = "" });
                }
                catch (Exception ex)
                {
                    // Keep the request for an idempotent retry. No silent fallback to another directory.
                    Save((Find(entry.Id) ?? entry) with { Error = "启动时变更失败：" + ex.Message });
                }
            }
        }
    }

    // null means queued; a message is an expected state conflict, not a thrown failure.
    public string? QueueInstall(string archivePath, IReadOnlyList<PluginRecord> current)
    {
        lock (_gate)
        {
            Check();
            return _installation.StageArchive(archivePath, (manifest, token) =>
            {
                var item = Find(manifest.Id) ?? Adopt(manifest.Id, current, manifest.Name);
                if (item.Id != manifest.Id) throw new InvalidDataException("更新包的稳定 ID 大小写必须与已安装插件完全一致。");
                if (item.ActiveVersion is null) _installation.RequireEmptyPluginDirectory(item.Id);
                if (item.Pending is not null) return PendingConflict;
                if (item.AwaitingLoad || item.Error.Length != 0)
                    return "先处理插件上次加载或变更错误，再更新。";
                if (_installation.VersionExists(manifest)) return "此版本已存在；请使用新版本号，不覆盖已安装代码。";
                if (item.ActiveVersion is { } active && Version.Parse(manifest.Version) <= Version.Parse(active))
                    return "更新包版本必须高于当前版本；恢复旧版本请使用回退。";
                var request = _installation.PrepareActivation(manifest, token, _paths.DataRoot);
                Save(item with { Name = manifest.Name, Pending = request, Error = "" });
                return null;
            });
        }
    }

    public string? QueueChange(string id, PluginChangeKind kind, IReadOnlyList<PluginRecord> current)
    {
        lock (_gate)
        {
            Check();
            if (kind is PluginChangeKind.Activate or PluginChangeKind.CleanHistory)
                throw new ArgumentException("安装和历史清理需要先确认对应的包或版本列表。", nameof(kind));
            var item = Find(id) ?? Adopt(id, current, id);
            // Abandoning a failed rollback removes only code; its data and recovery journal remain.
            if (item.Pending is not null && !(kind == PluginChangeKind.Uninstall &&
                item.Pending.Kind == PluginChangeKind.Rollback && item.Error.Length != 0)) return PendingConflict;
            if (item.ActiveVersion is null) return "插件尚未安装。";
            if (kind == PluginChangeKind.Rollback && item.Recovery is null) return "没有可回退版本。";
            Save(item with { Pending = new(kind, Guid.NewGuid().ToString("N"), _paths.DataRoot)
                { DestructiveStarted = item.Pending?.Kind == PluginChangeKind.Rollback }, Error = "" });
            return null;
        }
    }

    public void CancelPending(string id)
    {
        lock (_gate)
        {
            Check();
            var item = Find(id) ?? throw new InvalidOperationException("没有待处理变更。");
            if (item.Pending?.Kind is PluginChangeKind.Rollback or PluginChangeKind.Uninstall or PluginChangeKind.CleanHistory ||
                item.Error.Length != 0 && item.Pending?.Kind != PluginChangeKind.Activate)
                ValidateCancellation(item);
            if (item.Pending?.Kind == PluginChangeKind.Activate)
                _installation.CleanPendingActivation(item);
            Save(item with { Pending = null, Error = "" });
        }
    }

    private void ValidateCancellation(ManagedPlugin item)
    {
        var pending = item.Pending ?? throw new InvalidOperationException("没有待处理变更。");
        if (pending.Kind is PluginChangeKind.Rollback or PluginChangeKind.Uninstall or PluginChangeKind.CleanHistory && pending.DestructiveStarted != false)
            throw new InvalidOperationException("无法确认程序或数据尚未移动，不能取消变更。请保留恢复记录，退出并重新打开软件重试。");
        if (pending.Kind == PluginChangeKind.CleanHistory)
        {
            if (_installation.HasRemoval(pending.Token))
                throw new IOException("历史版本已进入清理目录，不能取消变更；请重新启动后继续清理。");
            return;
        }
        if (pending.Kind == PluginChangeKind.Uninstall)
        {
            if (!PluginFiles.DirectoryPresent(_installation.VersionPath(item.Id, item.ActiveVersion!)) ||
                _installation.HasRemoval(pending.Token))
                throw new IOException("活动目录已离开原位或卸载回收目录已存在，不能取消变更。");
            return;
        }
        _installation.ValidateVersion(item.Id, item.ActiveVersion!);
        if (pending.Kind == PluginChangeKind.Rollback)
            PluginRecoverySnapshots.ValidateCancellation(_paths.DataRoot, item.Id, item.Recovery!);
    }

    // Only code outside discovery is retained. Persist ownership before releasing the failed request.
    public void CompleteUninstallKeepingFiles(string id)
    {
        lock (_gate)
        {
            Check();
            var item = Find(id) ?? throw new InvalidOperationException("没有待卸载插件。");
            if (item.Pending is not { Kind: PluginChangeKind.Uninstall } pending || item.Error.Length == 0)
                throw new InvalidOperationException("没有失败的卸载请求。");
            if (PluginFiles.PathPresent(PluginFiles.Under(_paths.PluginRoot, item.Id)))
                throw new IOException("插件程序尚未移出安装目录，不能结束卸载。请检查目录权限或解除文件占用后，退出并重新打开软件重试。" +
                    (pending.DestructiveStarted == false ? "也可在插件页尝试“取消变更”。" : "无法确认程序尚未移动，当前不能取消变更。"));
            var retained = _state.RetainedRemovals;
            if (_installation.HasRemoval(pending.Token))
                retained = [.. retained, new(item.Id, pending.Token)];
            var next = item with { ActiveVersion = null, Pending = null, AwaitingLoad = false, Error = "" };
            SaveState(_state with { Plugins = Replace(next), RetainedRemovals = retained });
        }
    }

    public void CleanRetainedFiles(string id)
    {
        lock (_gate)
        {
            Check();
            foreach (var removal in _state.RetainedRemovals.Where(r => r.PluginId.Equals(id, StringComparison.OrdinalIgnoreCase)).ToArray())
            {
                _installation.DeleteRemoval(removal.Token);
                SaveState(_state with { RetainedRemovals = _state.RetainedRemovals.Where(r => r != removal).ToArray() });
            }
        }
    }

    public void RecordLoadResults(IReadOnlyList<PluginRecord> records)
    {
        lock (_gate)
        {
            Check();
            ManagedPlugin[]? updated = null;
            for (var i = 0; i < _state.Plugins.Length; i++)
            {
                var item = _state.Plugins[i];
                if (!item.AwaitingLoad || item.Error.Length != 0) continue;
                var record = records.FirstOrDefault(r => r.Manifest?.Id == item.Id && r.Manifest.Version == item.ActiveVersion);
                if (record?.State == PluginState.Disabled) continue;
                updated ??= _state.Plugins.ToArray();
                updated[i] = record?.State == PluginState.Loaded
                    ? item with { AwaitingLoad = false }
                    : item with { Error = "新版本未成功加载；可安排回退或卸载。" + (record?.Detail ?? "找不到活动版本。") };
            }
            if (updated is not null) SaveState(_state with { Plugins = updated });
        }
    }

    private ManagedPlugin Apply(ManagedPlugin item)
    {
        var pending = item.Pending!;
        // Code cleanup must also finish after a data reset or a restored root.
        if (pending.Kind is not (PluginChangeKind.Uninstall or PluginChangeKind.CleanHistory) &&
            !string.Equals(pending.DataRoot, _paths.DataRoot, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal))
            throw new InvalidOperationException("待处理变更属于另一个数据根目录，请使用安排变更时的配置启动。");
        switch (pending.Kind)
        {
            case PluginChangeKind.Activate:
            {
                var recovery = _installation.Activate(item, _paths.DataRoot);
                return item with { ActiveVersion = pending.Version, Recovery = recovery, AwaitingLoad = item.Enabled };
            }
            case PluginChangeKind.Enable: return item with { Enabled = true, AwaitingLoad = true };
            case PluginChangeKind.Disable: return item with { Enabled = false, AwaitingLoad = false };
            case PluginChangeKind.Uninstall:
                _installation.Uninstall(item, () => MarkDestructiveStarted(item));
                return item with { ActiveVersion = null, AwaitingLoad = false };
            case PluginChangeKind.Rollback:
                _installation.ValidateVersion(item.Id, item.Recovery!.Version);
                PluginRecoverySnapshots.Restore(_paths.DataRoot, item.Id, item.Recovery!, pending.DestructiveStarted, () => MarkDestructiveStarted(item));
                return item with { ActiveVersion = item.Recovery.Version, Recovery = null, AwaitingLoad = item.Enabled };
            case PluginChangeKind.CleanHistory:
                _installation.CleanHistory(item, () => MarkDestructiveStarted(item));
                return item with { Recovery = null };
            default: throw new InvalidDataException("未知插件变更。");
        }
    }

    private void MarkDestructiveStarted(ManagedPlugin item)
    {
        if (item.Pending!.DestructiveStarted != true)
            Save(item with { Pending = item.Pending with { DestructiveStarted = true } });
    }

    private ManagedPlugin? Find(string id) => _state.Plugins.FirstOrDefault(p => p.Id.Equals(id, StringComparison.OrdinalIgnoreCase));
    private const string PendingConflict = "此插件已有待重启变更；先取消或重启完成。";
    private static ManagedPlugin Adopt(string id, IReadOnlyList<PluginRecord> current, string name)
    {
        AppPaths.ValidateId(id);
        var records = current.Where(r => r.Manifest?.Id.Equals(id, StringComparison.OrdinalIgnoreCase) == true).ToArray();
        if (records.Length > 1 || records.Any(r => r.State == PluginState.Duplicate)) throw new InvalidOperationException("插件版本冲突，请先保留唯一的初始版本。");
        var record = records.SingleOrDefault();
        return new() { Id = record?.Manifest?.Id ?? id, Name = record?.Name ?? name, ActiveVersion = record?.Manifest?.Version, Enabled = record?.State != PluginState.Disabled };
    }
    private ManagedPlugin[] Replace(ManagedPlugin item) => [.. _state.Plugins.Where(p => !p.Id.Equals(item.Id, StringComparison.OrdinalIgnoreCase)), item];
    private void Save(ManagedPlugin item) => SaveState(_state with { Plugins = Replace(item) });
    private void SaveState(PluginManagementState next)
    {
        CheckStatePaths();
        StateChanging?.Invoke();
        try { _store.Save(next); _state = next; }
        finally
        {
            // Observation cannot turn a committed transaction into a failed install or destroy its staging.
            StateNotificationError = "";
            if (StateChanged is { } changed)
                foreach (Action observer in changed.GetInvocationList())
                    try { observer(); }
                    catch (Exception ex) { StateNotificationError += "插件状态通知失败：" + ex.Message + "\n"; }
        }
    }

    private void CheckStatePaths()
    {
        PluginFiles.Under(_installation.ManagementRoot, "state.json");
        PluginFiles.Under(_installation.ManagementRoot, "state.json.bak");
    }

    private void Check() => ObjectDisposedException.ThrowIf(_disposed, this);
    // Production keeps this handle until process exit, including late plugin cleanup after the timeout.
    public void Dispose() { lock (_gate) { if (_disposed) return; _disposed = true; _lease.Dispose(); } }

    public sealed record RecoveryMetadata : TractorTool.Contracts.IVersionedSettings
    {
        public int SchemaVersion { get; init; } = 1;
        public string Id { get; init; } = "";
        public string Version { get; init; } = "";
        public string DataRoot { get; init; } = "";
        public bool HadData { get; init; }
        public string Digest { get; init; } = "";
    }
}

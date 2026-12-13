using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using TractorTool.Contracts;
using TractorTool.Core.Plugins;
using TractorTool.Core.Storage;
using TractorTool.Platform;
using TractorTool.Services;
using TractorTool.UI;

namespace TractorTool.ViewModels;

public partial class PluginsViewModel(AppPaths paths, IRelayCommand showLogsCommand, PluginManager? manager = null, IAppLog? log = null) : ViewModelBase
{
    private IReadOnlyList<PluginRecord> _records = [];
    private IReadOnlyList<RegisteredPage> _pages = [];
    private IEnumerable<NavigationItem> _navigation = [];
    private bool _stopping;
    private Task _operation = Task.CompletedTask;
    public Func<Task<string?>>? PickArchiveAsync { get; set; }
    public Func<string, Task<bool>>? ConfirmAsync { get; set; }
    [ObservableProperty, NotifyPropertyChangedFor(nameof(CanInstall)), NotifyCanExecuteChangedFor(nameof(InstallCommand), nameof(CleanHistoryCommand))]
    private bool _managementAvailable = manager is not null;
    public bool CanInstall => ManagementAvailable && !IsBusy && !IsLoading && !_stopping;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(CanInstall)), NotifyCanExecuteChangedFor(nameof(InstallCommand), nameof(CleanHistoryCommand))]
    private bool _isBusy;
    public string PluginRoot => paths.PluginRoot;
    public string RecoveryRoot => Path.Combine(paths.DataRoot, "Data", ".plugin-backups");
    public IRelayCommand ShowLogsCommand { get; } = showLogsCommand;
    public ObservableCollection<PluginCard> Items { get; } = [];
    public ObservableCollection<PluginCard> FilteredItems { get; } = [];
    internal Action<IReadOnlyList<PluginCard>, string?>? CatalogUpdated { get; init; }
    public bool NoMatches => !IsLoading && !HasDirectoryError && HasItems && !string.IsNullOrWhiteSpace(Search) && !FilteredItems.Any();
    public bool HasItems => Items.Count != 0;
    public bool IsEmpty => !IsLoading && !HasDirectoryError && !HasItems;
    [ObservableProperty] private string _search = "";
    partial void OnSearchChanged(string value) => UpdateFilter();
    [ObservableProperty, NotifyPropertyChangedFor(nameof(HasOperationStatus))] private string _operationStatus = "";
    [ObservableProperty, NotifyPropertyChangedFor(nameof(HasDirectoryError)), NotifyPropertyChangedFor(nameof(IsEmpty)), NotifyPropertyChangedFor(nameof(NoMatches))] private string? _directoryError;
    public bool HasOperationStatus => !string.IsNullOrWhiteSpace(OperationStatus);
    public bool HasDirectoryError => !string.IsNullOrWhiteSpace(DirectoryError);
    [ObservableProperty] private string _summary = "正在检查本地插件…";
    [ObservableProperty, NotifyPropertyChangedFor(nameof(IsEmpty)), NotifyPropertyChangedFor(nameof(NoMatches)), NotifyPropertyChangedFor(nameof(CanInstall)), NotifyCanExecuteChangedFor(nameof(InstallCommand), nameof(CleanHistoryCommand))] private bool _isLoading = true;
    // Ready tools may be opened immediately. Management commands require the final catalog and journal.
    internal PluginCard PublishReady(int order, PluginRecord record, NavigationItem? navigation)
    {
        var card = new PluginCard("record:" + record.Directory, CardState(record, navigation)) { PluginOrder = order };
        Items.Insert(Items.Count(item => item.PluginOrder < order), card);
        Summary = $"已加载 {Items.Count} 个插件，正在完成启动…";
        UpdateFilter();
        OnPropertyChanged(nameof(HasItems));
        return card;
    }

    private static PluginCardState CardState(PluginRecord record, NavigationItem? item)
    {
        var state = record.State switch {
            PluginState.Loaded => "已启用", PluginState.Disabled => "已禁用",
            PluginState.Incompatible => "不兼容", PluginState.Invalid => "清单无效",
            PluginState.Duplicate => "版本冲突", PluginState.Failed => "加载失败", _ => "等待加载" };
        return new PluginCardState(record.Name, record.Manifest?.Version ?? "未知版本",
            record.Manifest?.Description ?? "无法读取插件信息。", state, record.Detail,
            record.State is not (PluginState.Loaded or PluginState.Disabled),
            item?.Icon ?? ToolIconKind.Tools, item?.OpenCommand)
        {
            IsLoaded = record.State == PluginState.Loaded,
            ImageSource = item?.ImageSource
        };
    }

    public void Update(IReadOnlyList<PluginRecord> records, string? directoryError, IReadOnlyList<RegisteredPage> pages,
        IEnumerable<NavigationItem> navigation)
    {
        _records = records;
        DirectoryError = directoryError;
        _pages = pages;
        _navigation = navigation.ToArray();
        Refresh();
        IsLoading = false;
    }

    private void Refresh()
    {
        var existing = Items.ToDictionary(p => p.Key, StringComparer.Ordinal);
        List<PluginCard> updated = [];
        void Add(string key, PluginCardState state)
        {
            if (existing.TryGetValue(key, out var card)) card.Apply(state);
            else card = new PluginCard(key, state);
            updated.Add(card);
        }
        var managed = manager?.Snapshot ?? [];
        foreach (var record in _records)
        {
            var management = managed.FirstOrDefault(p => p.Id == record.Manifest?.Id ||
                (p.ActiveVersion is not null && string.Equals(record.Directory, Path.Combine(paths.PluginRoot, p.Id, p.ActiveVersion), StringComparison.OrdinalIgnoreCase)));
            var page = _pages.FirstOrDefault(p => !p.IsSettings && p.PluginId == record.Manifest?.Id);
            var item = _navigation.FirstOrDefault(n => n.Key == page?.PluginId + "/" + page?.Id);
            var card = CardState(record, item);
            Add("record:" + record.Directory, WithManagement(card, record.Manifest?.Id ?? management?.Id, management, record.State == PluginState.Disabled,
                record.State != PluginState.Duplicate && (record.Manifest is not null || management is not null)));
        }
        foreach (var management in managed.Where(m => !_records.Any(r => r.Manifest?.Id == m.Id ||
            (m.ActiveVersion is not null && string.Equals(r.Directory, Path.Combine(paths.PluginRoot, m.Id, m.ActiveVersion), StringComparison.OrdinalIgnoreCase))) &&
            (m.ActiveVersion is not null || m.Pending is not null || manager!.RetainedRemovals.Any(r => r.PluginId.Equals(m.Id, StringComparison.OrdinalIgnoreCase)))))
        {
            Add("managed:" + management.Id, WithManagement(new(management.Name, management.ActiveVersion ?? management.Pending?.Version ?? "",
                "", management.ActiveVersion is null ? management.Pending is null ? "已卸载" : "待安装" : "未加载", management.Error,
                management.Error.Length != 0, ToolIconKind.Tools, null), management.Id, management, !management.Enabled, true));
        }
        Synchronize(Items, updated);
        UpdateFilter();
        Summary = $"{Items.Count} 个本地插件 · {Items.Count(p => p.IsLoaded)} 个已启用";
        if (!string.IsNullOrEmpty(manager?.StateNotificationError)) OperationStatus = manager.StateNotificationError;
        OnPropertyChanged(nameof(HasItems));
        OnPropertyChanged(nameof(IsEmpty));
        CatalogUpdated?.Invoke(Items, DirectoryError);
    }

    private void UpdateFilter()
    {
        Synchronize(FilteredItems, Items.Where(p => string.IsNullOrWhiteSpace(Search) ||
            p.Name.Contains(Search, StringComparison.CurrentCultureIgnoreCase)).ToArray());
        OnPropertyChanged(nameof(NoMatches));
    }

    private PluginCardState WithManagement(PluginCardState card, string? id, ManagedPlugin? item, bool disabled, bool valid)
    {
        if (!ManagementAvailable || manager is null || id is null || !valid) return card;
        var pending = item?.Pending;
        var enabled = item?.Enabled ?? !disabled;
        var text = pending?.Kind switch {
            PluginChangeKind.Activate => "重启后安装 " + pending.Version, PluginChangeKind.Enable => "重启后启用",
            PluginChangeKind.Disable => "重启后禁用", PluginChangeKind.Uninstall => "重启后卸载（保留数据）",
            PluginChangeKind.Rollback => "重启后回退到 " + item!.Recovery?.Version,
            PluginChangeKind.CleanHistory => "重启后清理历史版本：" + string.Join("、", pending.HistoryVersions!), _ => "" };
        if (!string.IsNullOrEmpty(item?.Error)) text += (text.Length == 0 ? "" : "\n") + item.Error;
        var retained = manager.RetainedRemovals.Any(r => r.PluginId.Equals(id, StringComparison.OrdinalIgnoreCase));
        if (retained) text += (text.Length == 0 ? "" : "\n") + "程序残留已保留在卸载回收目录，可稍后重试清理；插件数据与恢复快照不受影响。";
        var failedRollback = pending?.Kind == PluginChangeKind.Rollback && item!.Error.Length != 0;
        return card with {
            PendingText = text,
            RequestedEnabled = pending?.Kind == PluginChangeKind.Enable || (pending?.Kind != PluginChangeKind.Disable && enabled),
            ToggleCommand = pending?.Kind is PluginChangeKind.Enable or PluginChangeKind.Disable && item!.Error.Length == 0
                ? new AsyncRelayCommand(() => CancelChangeAsync(id))
                : pending is null && (item is null || item.ActiveVersion is not null)
                    ? new AsyncRelayCommand(() => ChangeAsync(id, enabled ? PluginChangeKind.Disable : PluginChangeKind.Enable)) : null,
            UninstallCommand = (pending is null || failedRollback) && (item is null || item.ActiveVersion is not null)
                ? new AsyncRelayCommand(() => ChangeAsync(id, PluginChangeKind.Uninstall)) : null,
            RollbackCommand = pending is null && item?.ActiveVersion is not null && item.Recovery is not null
                ? new AsyncRelayCommand(() => ChangeAsync(id, PluginChangeKind.Rollback)) : null,
            CancelChangeCommand = pending is not null && (pending.Kind == PluginChangeKind.Activate ||
                pending.Kind is PluginChangeKind.Enable or PluginChangeKind.Disable || pending.DestructiveStarted == false)
                ? new AsyncRelayCommand(() => CancelChangeAsync(id)) : null,
            FinishUninstallCommand = pending?.Kind == PluginChangeKind.Uninstall && item!.Error.Length != 0
                ? new AsyncRelayCommand(() => FinishUninstallAsync(id)) : null,
            CleanRetainedFilesCommand = retained ? new AsyncRelayCommand(() => CleanRetainedFilesAsync(id)) : null
        };
    }

    [RelayCommand(CanExecute = nameof(CanInstall))]
    private Task InstallAsync() => RunOperationAsync(async () =>
    {
        var file = PickArchiveAsync is null ? null : await PickArchiveAsync();
        if (file is null || _stopping) return;
        await QueueArchiveAsync(file);
    });

    // Picker and native drop share the same trust confirmation, serialization and validation.
    public Task InstallArchiveAsync(string file) => CanInstall
        ? RunOperationAsync(() => QueueArchiveAsync(file)) : Task.CompletedTask;

    private async Task QueueArchiveAsync(string file)
    {
        if (!Path.IsPathFullyQualified(file) || !string.Equals(Path.GetExtension(file), ".zip", StringComparison.OrdinalIgnoreCase))
        { ReportRejection("请选择一个本地 ZIP 插件包。"); return; }
        if (ConfirmAsync is null || !await ConfirmAsync("安装或更新此插件包？插件将在重启后执行，请仅选择可信来源。")) return;
        if (_stopping) return;
        var rejection = await Task.Run(() => manager!.QueueInstall(file, _records));
        if (rejection is not null) { ReportRejection(rejection); return; }
        OperationStatus = "插件包已校验，退出并重新打开软件后生效。";
        log?.Write("Plugins", OperationStatus);
    }

    [RelayCommand(CanExecute = nameof(CanInstall))]
    private Task CleanHistoryAsync() => RunOperationAsync(async () =>
    {
        var plan = await Task.Run(() => manager!.GetHistoryCleanup(_records));
        if (_stopping) return;
        if (plan.Count == 0)
        {
            OperationStatus = "暂无可清理的历史版本；有待生效变更或加载错误的插件需先处理后再清理。";
            return;
        }
        var versions = string.Join("\n", plan.Select(p => $"{p.Name}：{string.Join("、", p.Versions)}"));
        var message = "重启后清理以下插件历史版本？\n\n" + versions +
            "\n\n清理后将无法回退到列出的版本。当前版本、插件数据、恢复快照和外部依赖均保留。";
        if (ConfirmAsync is null || !await ConfirmAsync(message) || _stopping) return;
        var rejection = await Task.Run(() => manager!.QueueHistoryCleanup(plan, _records));
        if (rejection is not null) { ReportRejection(rejection); return; }
        OperationStatus = "历史版本清理已安排，退出并重新打开软件后生效。";
        log?.Write("Plugins", OperationStatus + "\n" + versions);
    });

    private Task CancelChangeAsync(string id) => RunOperationAsync(async () =>
    {
        await Task.Run(() => manager!.CancelPending(id));
        OperationStatus = "变更已取消；已有版本将在重启后继续使用。";
        log?.Write("Plugins", $"{id}：{OperationStatus}");
    });

    private Task ChangeAsync(string id, PluginChangeKind kind) => RunOperationAsync(async () =>
    {
        var message = kind switch {
            PluginChangeKind.Uninstall => "卸载此插件？重启后移除程序文件，保留插件数据和恢复快照。若回退已失败，将停止回退并保留其数据现场。",
            PluginChangeKind.Rollback => "回退此插件？重启后恢复旧版本及更新前的数据；当前数据另行保留。", _ => "" };
        if (message.Length != 0 && (ConfirmAsync is null || !await ConfirmAsync(message))) return;
        if (_stopping) return;
        var rejection = await Task.Run(() => manager!.QueueChange(id, kind, _records));
        if (rejection is not null) { ReportRejection(rejection); return; }
        OperationStatus = "变更已安排，退出并重新打开软件后生效。";
        log?.Write("Plugins", $"{id} · {kind}：{OperationStatus}" + (kind == PluginChangeKind.Uninstall ? RecoveryLocation(id) : ""));
    });

    private Task FinishUninstallAsync(string id) => RunOperationAsync(async () =>
    {
        if (ConfirmAsync is null || !await ConfirmAsync("结束失败的卸载？仅当程序已移出安装目录时才能完成。剩余程序文件将保留在回收目录并登记以便后续清理；插件数据和恢复快照保持原样。")) return;
        if (_stopping) return;
        await Task.Run(() => manager!.CompleteUninstallKeepingFiles(id));
        OperationStatus = "卸载已完成；保留的程序残留可稍后重试清理。";
        log?.Write("Plugins", $"{id}：{OperationStatus}" + RecoveryLocation(id));
    });

    private Task CleanRetainedFilesAsync(string id) => RunOperationAsync(async () =>
    {
        await Task.Run(() => manager!.CleanRetainedFiles(id));
        OperationStatus = "卸载后的程序残留已清理，插件数据和恢复快照保持原样。";
        log?.Write("Plugins", $"{id}：{OperationStatus}");
    });

    private void ReportRejection(string reason)
    {
        OperationStatus = reason;
        log?.Write(AppLogLevel.Error, "Plugins", "插件管理请求未执行：" + reason);
    }

    private string RecoveryLocation(string id) => manager!.Snapshot.FirstOrDefault(p => p.Id.Equals(id, StringComparison.OrdinalIgnoreCase))?.Recovery is { } recovery
        ? $" 恢复文件保留在：{Path.Combine(recovery.DataRoot, "Data", ".plugin-backups", recovery.Token)}" : "";

    private Task RunOperationAsync(Func<Task> operation)
    {
        if (_stopping || IsBusy || manager is null || !ManagementAvailable) return Task.CompletedTask;
        IsBusy = true;
        return _operation = CompleteOperationAsync(operation);
    }
    private async Task CompleteOperationAsync(Func<Task> operation)
    {
        try { await operation(); }
        catch (Exception ex) { log?.Write("Plugins", "插件管理操作失败", ex); OperationStatus = "插件变更失败：" + ex.Message; }
        finally { IsBusy = false; if (!_stopping) Refresh(); }
    }
    public async Task BeginShutdown()
    {
        _stopping = true;
        try { InstallCommand.NotifyCanExecuteChanged(); CleanHistoryCommand.NotifyCanExecuteChanged(); }
        finally { await _operation; }
    }
    [RelayCommand] private void OpenDirectory()
    {
        try { DesktopActions.OpenDirectory(PluginRoot); OperationStatus = ""; }
        catch (Exception ex) { OperationStatus = "无法打开插件目录：" + ex.Message; }
    }
    [RelayCommand] private void OpenRecoveryDirectory()
    {
        try
        {
            if (!Directory.Exists(RecoveryRoot)) { OperationStatus = "暂无插件恢复文件。"; return; }
            DesktopActions.OpenDirectory(RecoveryRoot);
            OperationStatus = "恢复文件按事务保存，snapshot.json 记录对应插件与版本：" + RecoveryRoot;
        }
        catch (Exception ex) { OperationStatus = "无法打开恢复文件目录：" + ex.Message; }
    }
}

using System.Collections.ObjectModel;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using TractorTool.Contracts;
using TractorTool.Contracts.Packages;
using TractorTool.Core.Packages;

namespace TractorTool.ViewModels;

public sealed class ExternalToolsViewModel : ObservableObject, IDisposable
{
    private readonly ExternalPackageService? _service;
    private readonly IAppLog _log;
    private readonly CancellationTokenSource _stopping = new();
    private readonly HashSet<PackageReference> _knownInstalled = [];
    private int _queued;
    private bool _disposed;
    private bool _cleaning;
    private string _status = "";
    private bool _savingSource;
    private bool _showSourceForm;
    private string _sourceName = "";
    private string _sourceAddress = "";
    private string _sourceFormError = "";
    private string _searchText = "";
    private int _selectedCategoryIndex;
    private int _sourceKindIndex;
    private Func<string, string, CancellationToken, Task<bool>>? _confirm;
    public ObservableCollection<PackageCardViewModel> Cards { get; } = [];
    public ObservableCollection<PackageCardViewModel> VisibleCards { get; } = [];
    public ObservableCollection<DependencySource> Sources { get; } = [];
    public ObservableCollection<EnvironmentCardViewModel> EnvironmentCards { get; } = [];
    public ObservableCollection<EnvironmentCardViewModel> VisibleEnvironmentCards { get; } = [];
    public IReadOnlyList<string> PackageCategories { get; } = ["外部工具", "DLL 运行库", "Python 环境", "Node 环境"];
    public int SelectedCategoryIndex
    {
        get => _selectedCategoryIndex;
        set
        {
            if (value < 0 || value >= PackageCategories.Count || !SetProperty(ref _selectedCategoryIndex, value)) return;
            FilterCards();
        }
    }
    public IReadOnlyList<string> SourceKinds { get; } = ["GitHub Releases", "Python 包索引", "npm registry", "HTTPS 文件来源"];
    public int SourceKindIndex
    {
        get => _sourceKindIndex;
        set { if (value < 0 || value >= SourceKinds.Count || !SetProperty(ref _sourceKindIndex, value)) return; OnPropertyChanged(nameof(SourceHelp)); OnPropertyChanged(nameof(SourcePlaceholder)); }
    }
    public string SourceHelp => SourceKindIndex switch
    {
        0 => "公开 GitHub Enterprise Release 的 ZIP 附件。",
        1 => "公开 PyPI 兼容索引，供 Python 环境或插件声明的运行库使用。自定义索引的附件须来自同一主机。",
        2 => "公开 npm 兼容 registry；按插件锁文件安装，禁用安装脚本与配置钩子。",
        _ => "公开的 HTTPS 下载目录，供插件获取固定版本的运行库文件。"
    };
    public string SourcePlaceholder => SourceKindIndex switch
    {
        0 => "https://github.example.com/api/v3/",
        1 => "https://packages.example.com/simple/",
        2 => "https://registry.example.com/",
        _ => "https://downloads.example.com/releases/"
    };
    public bool ShowSourceForm { get => _showSourceForm; set => SetProperty(ref _showSourceForm, value); }
    public string SourceName { get => _sourceName; set { if (SetProperty(ref _sourceName, value)) AddSourceCommand.NotifyCanExecuteChanged(); } }
    public string SourceAddress { get => _sourceAddress; set { if (SetProperty(ref _sourceAddress, value)) AddSourceCommand.NotifyCanExecuteChanged(); } }
    public string SourceFormError
    {
        get => _sourceFormError;
        private set { if (SetProperty(ref _sourceFormError, value)) OnPropertyChanged(nameof(HasSourceFormError)); }
    }
    public bool HasSourceFormError => SourceFormError.Length != 0;
    public string SearchText { get => _searchText; set { if (SetProperty(ref _searchText, value)) FilterCards(); } }
    public bool IsEmpty => VisibleCards.Count == 0 && VisibleEnvironmentCards.Count == 0;
    public string EmptyMessage => !string.IsNullOrWhiteSpace(SearchText) ? "当前分类没有找到匹配的依赖。" :
        $"尚未安装{PackageCategories[SelectedCategoryIndex]}。插件首次使用时会提示准备。";
    public string Summary => $"{VisibleCards.Count(c => c.IsInstalled) + VisibleEnvironmentCards.Count(c => c.IsInstalled)} 个已安装 · {VisibleCards.Count(c => c.CanRemove) + VisibleEnvironmentCards.Count(c => c.CanRemove)} 个可清理";
    public bool HasCleanup => VisibleCards.Any(c => c.CanRemove) || VisibleEnvironmentCards.Any(c => c.CanRemove);
    public string Error => string.Join("\n",
        new[] { _service?.SourceError, _service?.ReferenceError, _service?.Python.Error, _service?.Node.Error, _status }
            .SelectMany(error => (error ?? "").Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
            .Distinct(StringComparer.Ordinal));
    public bool HasError => Error.Length != 0;
    public IAsyncRelayCommand CleanCommand { get; }
    public IAsyncRelayCommand CleanEnvironmentCacheCommand { get; }
    public bool HasEnvironmentCache => SelectedCategoryIndex switch
    {
        2 => _service?.Python.CanCleanCache == true,
        3 => _service?.Node.CanCleanCache == true,
        _ => false
    };
    public string CleanCacheLabel => SelectedCategoryIndex == 3 ? "清理 Node 下载缓存" : "清理 Python 下载缓存";
    public IAsyncRelayCommand AddSourceCommand { get; }
    public IAsyncRelayCommand<DependencySource> RemoveSourceCommand { get; }
    public IRelayCommand<PackageCardViewModel> OpenCommand { get; }

    public ExternalToolsViewModel(ExternalPackageService? service, Action<PackageCardViewModel> open, IAppLog log)
    {
        _service = service;
        _log = log;
        OpenCommand = new RelayCommand<PackageCardViewModel>(card => { if (!_disposed && card is not null) open(card); });
        CleanCommand = new AsyncRelayCommand(CleanAsync, () => !_disposed && !_cleaning && HasCleanup);
        CleanEnvironmentCacheCommand = new AsyncRelayCommand(CleanEnvironmentCacheAsync, () => !_disposed && !_cleaning && HasEnvironmentCache);
        AddSourceCommand = new AsyncRelayCommand(() => SaveSourceAsync(null), () => !_disposed && !_savingSource && _service is not null &&
            !string.IsNullOrWhiteSpace(SourceName) && !string.IsNullOrWhiteSpace(SourceAddress));
        RemoveSourceCommand = new AsyncRelayCommand<DependencySource>(s => SaveSourceAsync(s),
            s => !_disposed && !_savingSource && _service is not null && s is { IsDefault: false });
        if (service is not null) service.Changed += OnChanged;
        Refresh();
    }
    public void ConnectConfirmation(Func<string, string, CancellationToken, Task<bool>>? confirm)
    {
        _confirm = confirm;
        if (_service is not null) _service.ConfirmInstallAsync = confirm is null ? null : (prompt, token) => confirm(
            prompt.IsRepair ? "重新安装依赖" : "安装依赖",
            $"{prompt.RequestedBy} 需要 {prompt.Definition.Name} {prompt.Definition.Package.Version}。\n{prompt.Definition.Description}\n\n" +
            $"来源：{prompt.Definition.SourceUri.AbsoluteUri}\n许可：{prompt.Definition.License}\n" +
            (prompt.Definition.Archives.Count == 0 ? "" : $"下载 {prompt.Definition.Archives.Count} 份文件，来自 " +
                string.Join("、", prompt.Definition.Archives.Select(a => a.Url.Host).Distinct()) + "。\n") +
            (prompt.IsRepair ? "将替换此版本损坏的依赖文件。\n" : "") +
            "安装后供插件共用，卸载插件时会保留。是否继续？", token);
        if (_service is not null) _service.Python.ConfirmInstallAsync = confirm is null ? null : (prompt, token) => confirm(
            prompt.IsRepair ? "重新准备 Python 环境" : "准备 Python 环境",
            $"{prompt.Definition.PluginName} 需要独立的 Python {prompt.Definition.PythonVersion} 环境。\n{prompt.Definition.Description}\n\n" +
            $"来源：{prompt.Definition.Source}\n由 uv {prompt.Definition.UvVersion} 按插件锁文件安装；Python 和 uv 从官方 GitHub 下载。\n" +
            "仅此插件可用，不改变系统 Python。插件升级后依赖不变可复用。卸载后可在 Packages 中清理。是否继续？", token);
        if (_service is not null) _service.Node.ConfirmInstallAsync = confirm is null ? null : (prompt, token) => confirm(
            prompt.IsRepair ? "重新准备 Node 环境" : "准备 Node 环境",
            $"{prompt.Definition.PluginName} 需要独立的 Node {prompt.Definition.NodeVersion} 环境。\n{prompt.Definition.Description}\n\n" +
            $"来源：{prompt.Definition.Source}\n由 pnpm {prompt.Definition.PnpmVersion} 按插件锁文件安装；Node 和 pnpm 从官方来源下载。\n" +
            "仅此插件可用，不改变系统 Node。插件升级后依赖不变可复用。卸载后可在 Packages 中清理。是否继续？", token);
    }
    private void OnChanged()
    {
        if (Interlocked.Exchange(ref _queued, 1) != 0) return;
        Dispatcher.UIThread.Post(() => { Interlocked.Exchange(ref _queued, 0); if (!_disposed) Refresh(); });
    }
    private void Refresh()
    {
        var packages = _service?.GetPackages() ?? [];
        foreach (var item in packages.Where(p => p.IsInstalled)) _knownInstalled.Add(item.Package);
        var snapshots = packages.Where(p => p.IsInstalled || p.Status.CanCancel ||
            (_knownInstalled.Contains(p.Package) && p.Status.Phase == PackagePhase.Failed)).ToArray();
        foreach (var stale in Cards.Where(c => !snapshots.Any(s => s.Package == c.Key)).ToArray())
        { stale.MarkUnavailable(); Cards.Remove(stale); }
        foreach (var snapshot in snapshots)
        {
            var card = Cards.FirstOrDefault(c => c.Key == snapshot.Package);
            if (card is null) Cards.Add(new(_service!, snapshot, _stopping.Token,
                (title, message, token) => _confirm?.Invoke(title, message, token) ?? Task.FromResult(false)));
            else card.Refresh(snapshot);
        }
        var environments = (_service?.Python.GetEnvironments() ?? []).Select(EnvironmentCardSnapshot.From)
            .Concat((_service?.Node.GetEnvironments() ?? []).Select(EnvironmentCardSnapshot.From)).ToArray();
        foreach (var stale in EnvironmentCards.Where(c => !environments.Any(e => e.Identity == c.Identity)).ToArray())
        { stale.MarkUnavailable(); EnvironmentCards.Remove(stale); }
        foreach (var item in environments)
        {
            var card = EnvironmentCards.FirstOrDefault(c => c.Identity == item.Identity);
            if (card is null) EnvironmentCards.Add(new(item,
                (identity, token) => item.Runtime == "Python" ? _service!.Python.InstallAsync(identity, token) : _service!.Node.InstallAsync(identity, token),
                identity => item.Runtime == "Python" ? _service!.Python.RemoveAsync(identity) : _service!.Node.RemoveAsync(identity),
                identity => { if (item.Runtime == "Python") _service!.Python.Cancel(identity); else _service!.Node.Cancel(identity); }, _stopping.Token,
                (title, message, token) => _confirm?.Invoke(title, message, token) ?? Task.FromResult(false)));
            else card.Refresh(item);
        }
        var sources = _service?.GetSources() ?? [];
        if (!Sources.SequenceEqual(sources)) { Sources.Clear(); foreach (var source in sources) Sources.Add(source); }
        FilterCards();
        OnPropertyChanged(string.Empty);
        AddSourceCommand.NotifyCanExecuteChanged(); RemoveSourceCommand.NotifyCanExecuteChanged();
    }
    private void FilterCards()
    {
        var query = SearchText.Trim();
        var visible = Cards.Where(c => SelectedCategoryIndex == (c.Kind == PackageKind.NativeLibrary ? 1 : 0) &&
            (c.Name.Contains(query, StringComparison.OrdinalIgnoreCase) || c.Key.Id.Contains(query, StringComparison.OrdinalIgnoreCase) ||
             c.Key.Version.Contains(query, StringComparison.OrdinalIgnoreCase))).ToArray();
        foreach (var card in VisibleCards.Except(visible).ToArray()) VisibleCards.Remove(card);
        // ponytail: quadratic reconciliation for small installed lists; use a keyed diff if package counts become large.
        for (var i = 0; i < visible.Length; i++)
        {
            var existing = VisibleCards.IndexOf(visible[i]);
            if (existing < 0) VisibleCards.Insert(i, visible[i]);
            else if (existing != i) VisibleCards.Move(existing, i);
        }
        var environments = EnvironmentCards.Where(c => SelectedCategoryIndex == c.CategoryIndex && c.SearchText.Contains(query, StringComparison.OrdinalIgnoreCase)).ToArray();
        foreach (var card in VisibleEnvironmentCards.Except(environments).ToArray()) VisibleEnvironmentCards.Remove(card);
        for (var i = 0; i < environments.Length; i++)
        {
            var existing = VisibleEnvironmentCards.IndexOf(environments[i]);
            if (existing < 0) VisibleEnvironmentCards.Insert(i, environments[i]);
            else if (existing != i) VisibleEnvironmentCards.Move(existing, i);
        }
        OnPropertyChanged(nameof(IsEmpty)); OnPropertyChanged(nameof(EmptyMessage));
        OnPropertyChanged(nameof(Summary)); OnPropertyChanged(nameof(HasCleanup)); OnPropertyChanged(nameof(HasEnvironmentCache)); OnPropertyChanged(nameof(CleanCacheLabel));
        CleanCommand.NotifyCanExecuteChanged(); CleanEnvironmentCacheCommand.NotifyCanExecuteChanged();
    }
    private async Task SaveSourceAsync(DependencySource? remove)
    {
        if (_disposed || _savingSource || _service is null) return;
        var name = SourceName; var address = SourceAddress;
        var kind = SourceKindIndex switch
        {
            0 => DependencySourceKind.GitHub,
            1 => DependencySourceKind.PythonIndex,
            2 => DependencySourceKind.NpmRegistry,
            _ => DependencySourceKind.Https
        };
        _savingSource = true; _status = ""; SourceFormError = ""; Refresh();
        try
        {
            if (remove is null && _service.GetSourceAdditionError(name, address, kind) is { } error)
            {
                SourceFormError = error;
                _log.Write(AppLogLevel.Warning, "Packages", "未添加依赖来源：" + error);
                return;
            }
            await Task.Run(() => { if (remove is null) _service.AddSource(name, address, kind); else _service.RemoveSource(remove); });
            if (remove is null && SourceName == name && SourceAddress == address)
            { SourceName = ""; SourceAddress = ""; ShowSourceForm = false; }
        }
        catch (Exception ex)
        {
            var message = "依赖来源未保存：" + ex.Message;
            if (remove is null) SourceFormError = message; else _status = message;
            _log.Write("Packages", "保存依赖来源失败", ex);
        }
        finally { _savingSource = false; if (!_disposed) Refresh(); }
    }
    private async Task CleanAsync()
    {
        if (_service is null || _confirm is null || _disposed) return;
        // Freeze the visible selection before confirmation; never clean another category or hidden search result.
        var visiblePackages = VisibleCards.Select(c => c.Key).ToHashSet();
        var candidates = _service.GetPackages().Where(p => p.CanRemove && visiblePackages.Contains(p.Package)).ToArray();
        var environmentCandidates = VisibleEnvironmentCards.Where(c => c.CanRemove).ToArray();
        if (candidates.Length == 0 && environmentCandidates.Length == 0) return;
        _cleaning = true; _status = ""; Refresh();
        try
        {
            var size = (candidates.Sum(p => p.Status.InstalledBytes ?? 0) + environmentCandidates.Sum(p => p.InstalledBytes)) / 1048576d;
            var names = candidates.Select(p => $"{p.Definition?.Name ?? p.Package.Id} {p.Package.Version}")
                .Concat(environmentCandidates.Select(p => p.CleanupName));
            if (!await _confirm("清理未引用的依赖", string.Join("\n", names) +
                $"\n\n共 {candidates.Length + environmentCandidates.Length} 个，约 {size:0.0} MiB。以后需要时可以重新下载。", _stopping.Token)) return;
            foreach (var item in candidates)
            {
                _stopping.Token.ThrowIfCancellationRequested();
                // The service rechecks references and leases atomically before each removal.
                if (_service.GetPackages().Any(p => p.Package == item.Package && p.CanRemove))
                    await _service.RemoveAsync(item.Package);
            }
            foreach (var item in environmentCandidates)
            {
                _stopping.Token.ThrowIfCancellationRequested();
                if (item.CanRemove) await item.RemoveAsync();
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { _status = "清理未完成：" + ex.Message; }
        finally { _cleaning = false; if (!_disposed) Refresh(); }
    }
    private async Task CleanEnvironmentCacheAsync()
    {
        if (_service is null || _confirm is null || _disposed || !HasEnvironmentCache) return;
        var cleanNode = SelectedCategoryIndex == 3;
        try
        {
            if (!await _confirm(CleanCacheLabel, "保留已安装环境和插件业务数据。以后准备依赖可能需要重新下载。是否继续？", _stopping.Token)) return;
            _stopping.Token.ThrowIfCancellationRequested();
            _cleaning = true; _status = ""; Refresh();
            if (cleanNode) await _service.Node.CleanCacheAsync(_stopping.Token);
            else await _service.Python.CleanCacheAsync(_stopping.Token);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { _status = ex.Message; }
        finally { _cleaning = false; if (!_disposed) Refresh(); }
    }
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        ConnectConfirmation(null);
        if (_service is not null) _service.Changed -= OnChanged;
        _stopping.Cancel();
        foreach (var card in Cards) card.RefreshStopped();
        foreach (var card in EnvironmentCards) card.MarkUnavailable();
        CleanCommand.NotifyCanExecuteChanged(); AddSourceCommand.NotifyCanExecuteChanged(); RemoveSourceCommand.NotifyCanExecuteChanged();
        CleanEnvironmentCacheCommand.NotifyCanExecuteChanged();
    }
}

public sealed class PackageCardViewModel : ObservableObject
{
    private readonly ExternalPackageService _service;
    private readonly CancellationToken _stopping;
    private readonly Func<string, string, CancellationToken, Task<bool>> _confirm;
    private PackageListItem _item;
    private bool _operating;
    private string _operationError = "";
    public PackageReference Key => _item.Package;
    public PackageKind Kind => _item.Status.Kind;
    public string Name => _item.Definition?.Name ?? Key.Id;
    private bool IsNativeLibrary => Kind == PackageKind.NativeLibrary;
    public string Attribution => $"{(IsNativeLibrary ? "DLL 运行库" : "外部工具")} · 版本 {Key.Version} · {_item.Status.Rid}" +
        (_item.Definition is { } d ? $" · {d.License}" : "");
    public string Directory => _item.Status.Directory;
    public string Source => _item.Definition?.SourceUri.AbsoluteUri ?? "来源信息不可用。";
    public string SourceSummary => _item.Definition is { } d ? "来源：" +
        (d.Archives.Count != 0 ? $"{(d.SourceKind == DependencySourceKind.PythonIndex ? "PyPI" : "HTTPS")} · {d.SourceUri.Host}" :
            d.SourceUri.AbsolutePath.Contains("/releases/tag/", StringComparison.Ordinal) ?
                $"GitHub · {d.SourceUri.Host} / {string.Join("/", d.SourceUri.AbsolutePath.Split('/').Skip(1).Take(2))}" : d.SourceUri.Host) : "来源信息不可用";
    public string Description => _item.Definition?.Description ?? "安装资料不可用。";
    public string DownloadDetails => _item.Definition is not { } d ? "下载地址不可用。" : d.Archives.Count == 0 ? d.DownloadUri.AbsoluteUri :
        string.Join("\n\n", d.Archives.Select(a => $"{a.Url.AbsoluteUri}\nSHA256：{a.Sha256}"));
    public string ContentsTitle => IsNativeLibrary ? "提供的运行库" : "提供的工具";
    public string ContentsNames => string.Join("、", IsNativeLibrary ? _item.Definition?.Libraries.Keys ?? [] : _item.Definition?.Tools.Keys ?? []);
    public string Sha256 => _item.Definition?.Sha256 ?? "无校验信息";
    public string Sha256Title => _item.Definition?.Archives.Count > 0 ? "组合声明 SHA256" : "SHA256 校验值";
    public bool IsInstalled => _item.IsInstalled;
    public string SizeText => _item.Status.InstalledBytes is { } size ? $"{size / 1048576d:0.0} MiB" : "";
    public string RequiredBy => _item.RequiredBy.Count == 0 ? "没有插件引用" : "引用插件：" + string.Join("、", _item.RequiredBy);
    public string Users => _item.Status.Users.Count == 0 ? "" : "正在使用：" + string.Join("、", _item.Status.Users);
    public bool HasUsers => Users.Length != 0;
    public bool IsRetained => _item.Status.RetainedBy.Count != 0;
    public string RetentionMessage => !IsRetained ? "" :
        "本次启动已使用：" + string.Join("、", _item.Status.RetainedBy) + "。退出软件后才可修复或清理。";
    public string Error => _operationError.Length != 0 ? _operationError : _item.Status.Error;
    public bool HasError => Error.Length != 0;
    public bool CanRemove => !_stopping.IsCancellationRequested && !_operating && _item.CanRemove;
    public bool CanInstall => !_stopping.IsCancellationRequested && !_operating && _item.CanInstall;
    public bool CanCancel => !_stopping.IsCancellationRequested && _item.Status.CanCancel;
    public bool IsBusy => _item.Status.Phase is PackagePhase.Downloading or PackagePhase.Verifying or PackagePhase.Installing;
    public bool IsIndeterminate => _item.Status.Phase != PackagePhase.Downloading || _item.Status.TotalBytes is not > 0;
    public double Progress => _item.Status.TotalBytes is > 0 ? Math.Clamp(100d * _item.Status.DownloadedBytes / _item.Status.TotalBytes.Value, 0, 100) : 0;
    public string InstallLabel => _item.Status.Phase == PackagePhase.Ready && _item.Definition?.Archives.Count > 0
        ? "检查完整性" : IsInstalled ? "重新安装" : "安装";
    public string StatusText => _item.Status.Phase switch
    {
        PackagePhase.Missing => "未安装",
        PackagePhase.Downloading => $"正在下载 {_item.Status.DownloadedBytes / 1048576d:0.0} MiB",
        PackagePhase.Verifying => "正在校验",
        PackagePhase.Installing => "正在处理依赖文件",
        PackagePhase.Ready => "已安装",
        _ => "需要处理"
    };
    public IAsyncRelayCommand InstallCommand { get; }
    public IAsyncRelayCommand RemoveCommand { get; }
    public IRelayCommand CancelCommand { get; }
    public PackageCardViewModel(ExternalPackageService service, PackageListItem item, CancellationToken stopping,
        Func<string, string, CancellationToken, Task<bool>> confirm)
    {
        _service = service; _item = item; _stopping = stopping; _confirm = confirm;
        InstallCommand = new AsyncRelayCommand(() => RunOperationAsync(async () =>
            { using var lease = await _service.TryRequestAsync(Key, "软件设置", _stopping); }), () => CanInstall);
        RemoveCommand = new AsyncRelayCommand(() => RunOperationAsync(async () =>
        {
            if (await _confirm("清理依赖", $"清理 {Name} {Key.Version}（{SizeText}）？以后需要时可重新安装。", _stopping) &&
                !_stopping.IsCancellationRequested)
                await _service.RemoveAsync(Key);
        }), () => CanRemove);
        CancelCommand = new RelayCommand(() => service.CancelInstall(Key), () => CanCancel);
    }
    private async Task RunOperationAsync(Func<Task> operation)
    {
        _operating = true; _operationError = ""; RefreshStopped();
        try { await operation(); }
        catch (OperationCanceledException) { }
        catch (Exception ex) { _operationError = ex.Message; }
        finally { _operating = false; RefreshStopped(); }
    }
    public void Refresh(PackageListItem item)
    {
        if (item.Status.Phase != _item.Status.Phase || item.Status.Error != _item.Status.Error) _operationError = "";
        _item = item;
        RefreshStopped();
    }
    public void MarkUnavailable() => Refresh(_item with { IsInstalled = false, CanInstall = false, CanRemove = false,
        Status = _item.Status with { Phase = PackagePhase.Missing, CanCancel = false, InstalledBytes = null, Error = "当前目录已不包含此包，请返回列表。" } });
    public void RefreshStopped()
    {
        OnPropertyChanged(string.Empty);
        InstallCommand.NotifyCanExecuteChanged(); RemoveCommand.NotifyCanExecuteChanged(); CancelCommand.NotifyCanExecuteChanged();
    }
}

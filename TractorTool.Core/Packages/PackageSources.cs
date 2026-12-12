using TractorTool.Contracts.Packages;

namespace TractorTool.Core.Packages;

public sealed partial class ExternalPackageService
{
    private readonly DependencySourceCatalog _sources;
    // A Release lookup belongs to an endpoint and asset. Only a verified artifact can be shared across mirrors.
    private readonly Dictionary<(PackageReference Package, string Source, string Repository, string Tag, string Asset),
        Task<InstallSource?>> _resolutions = [];

    public IReadOnlyList<DependencySource> GetSources()
    {
        lock (_gate) return _sources.Snapshot();
    }

    /// <summary>Read-only source policy used before services start, including data-root migration.</summary>
    public static IReadOnlyList<DependencySource> ReadConfiguredSources(string file)
        => DependencySourceCatalog.ReadConfiguredSources(file);

    public void AddSource(string name, string address)
        => AddSource(name, address, DependencySourceKind.GitHub);

    public string? GetSourceAdditionError(string name, string address, DependencySourceKind kind)
    {
        try
        {
            var source = DependencySourceCatalog.CreateSource(name, address, kind);
            lock (_gate)
            {
                EnsureRunning();
                return _sources.GetAdditionError(source);
            }
        }
        catch (InvalidDataException ex) { return ex.Message; }
    }

    public void AddSource(string name, string address, DependencySourceKind kind)
    {
        var source = DependencySourceCatalog.CreateSource(name, address, kind);
        lock (_gate)
        {
            EnsureRunning();
            _sources.Add(source);
        }
        _log.Write("Packages", $"已添加依赖来源：{source.Name}。"); Notify();
    }

    public void RemoveSource(DependencySource source)
    {
        lock (_gate)
        {
            EnsureRunning();
            _sources.Remove(source);
        }
        _log.Write("Packages", $"已移除依赖来源：{source.Name}；保留已安装包。"); Notify();
    }

    internal bool IsPythonSourceAllowed(string source)
    {
        lock (_gate) return _sources.IsAllowed(DependencySourceKind.PythonIndex, source);
    }

    internal bool IsNodeSourceAllowed(string source)
    {
        lock (_gate) return _sources.IsAllowed(DependencySourceKind.NpmRegistry, source);
    }

    private bool HasDownload(PackageReference package) => _references.Dependencies.Any(d => d.Package == package &&
        d.Downloads?.Any(p => p.Rid == _rid) == true);

    private PackageDownload? DeclaredDownload(PackageReference package, PackageDefinition? installed = null, string? owner = null)
    {
        PackageDefinition? definition = null;
        PackageDownload? recipe = null;
        foreach (var dependency in _references.Dependencies)
        {
            if (dependency.Package != package || dependency.Downloads is null) continue;
            foreach (var candidate in dependency.Downloads)
            {
                if (candidate.Rid != _rid) continue;
                // Equivalent GitHub packages can use different endpoints. A requesting plugin's
                // declared source takes precedence over discovery order, never over integrity.
                if (definition is null) definition = candidate.Definition(package);
                else PackageDefinitions.RequireSameArtifact(definition, candidate.Definition(package));
                if (recipe is null || dependency.PluginId == owner) recipe = candidate;
            }
        }
        if (definition is null) return null;
        if (_pendingReceipts.TryGetValue(package, out var pending) && pending?.ArchiveHash is { Length: 64 } hash &&
            hash.All(Uri.IsHexDigit) && !string.Equals(hash, definition.Sha256, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException($"{package.Id} {package.Version} 的下载声明与原安装校验值冲突，请插件作者使用新版本或独立标识。");
        if (installed is not null) PackageDefinitions.RequireSameArtifact(installed, definition);
        return recipe;
    }

    private Task<InstallSource?> EnsureSourceAsync(PackageReference package, CancellationToken token, bool supportsNativeLibraries = true,
        string? owner = null)
    {
        token.ThrowIfCancellationRequested();
        lock (_gate)
        {
            EnsureRunning();
            RecoverBeforeRequest(package);
            _entries.TryGetValue(package, out var e);
            if (e is not null && !e.CanValidateInstalled) { RequireOwnedFiles(e); RequireNotRetained(e); }
            var recipe = DeclaredDownload(package, e?.Definition, owner);
            RequireSupportedKind(e?.Definition.Kind ?? recipe?.Kind ?? PackageKind.Tool, supportsNativeLibraries);
            if (e is not null && (e.CanValidateInstalled || e.Preparation is not null || e.Operation is not null))
                return Task.FromResult(e.Source);
            if (recipe is null && e?.Source is { } cached && e.Definition.Archives.Count == 0)
            {
                RequireInstallSource(cached);
                return Task.FromResult<InstallSource?>(cached);
            }
            var native = recipe?.Archives.Count > 0 ? PackageDefinitions.Snapshot(recipe.Definition(package)) :
                recipe is null && e?.Definition.Archives.Count > 0 ? e.Definition : null;
            if (native is not null)
            {
                _sources.RequireArchiveSource(native);
                if (e is null) _entries.Add(package, new Entry(native, _storage.PackageDirectory(native)));
                return Task.FromResult<InstallSource?>(new(native));
            }
            if (recipe is null)
                throw new NotSupportedException($"{package.Id} {package.Version} 尚无 {_rid} 的 GitHub 安装资料，请更新或联系插件作者。");
            _sources.RequireGitHubSource(recipe.Source);
            var lookup = (package, recipe.Source, recipe.Repository, recipe.Tag, recipe.Asset);
            if (!_resolutions.TryGetValue(lookup, out var task))
            {
                var completion = new TaskCompletionSource<InstallSource?>(TaskCreationOptions.RunContinuationsAsynchronously);
                task = completion.Task; _resolutions.Add(lookup, task); _operations.Add(task);
                _ = task.ContinueWith(t => _ = t.Exception, TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously);
                _ = Task.Run(async () =>
                {
                    Exception? failure = null;
                    InstallSource? resolved = null;
                    try
                    {
                        var definition = await _installer.ResolveGitHubAsync(package, recipe, _stopping.Token).ConfigureAwait(false);
                        lock (_gate)
                        {
                            EnsureRunning();
                            _sources.RequireGitHubSource(recipe.Source);
                            _ = DeclaredDownload(package, definition);
                            if (_entries.TryGetValue(package, out var previous))
                                PackageDefinitions.RequireSameArtifact(previous.Definition, definition);
                            else _entries.Add(package, new Entry(definition, _storage.PackageDirectory(definition)));
                            // A second lookup may finish before this caller reserves the shared prompt.
                            // Only the reservation winner may cache its own source on the package entry.
                            resolved = new(definition, recipe.Source);
                        }
                    }
                    catch (Exception ex) { failure = ex; }
                    finally
                    {
                        lock (_gate)
                        {
                            _resolutions.Remove(lookup); _operations.Remove(completion.Task);
                            if (failure is OperationCanceledException canceled) completion.TrySetCanceled(canceled.CancellationToken);
                            else if (failure is not null) completion.TrySetException(failure);
                            else completion.TrySetResult(resolved);
                        }
                        Notify();
                    }
                });
            }
            return task.WaitAsync(token);
        }
    }

    private sealed record InstallSource(PackageDefinition Definition, string? GitHubSource = null);

    private void RequireInstallSource(InstallSource source)
    {
        _sources.RequireArchiveSource(source.Definition);
        // Constructor-supplied definitions remain independent of configured GitHub sources.
        if (source.GitHubSource is { } gitHubSource) _sources.RequireGitHubSource(gitHubSource);
    }
}

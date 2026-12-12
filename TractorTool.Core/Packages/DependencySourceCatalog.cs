using System.Text.Json;
using TractorTool.Contracts;
using TractorTool.Core.Storage;

namespace TractorTool.Core.Packages;

/// <summary>The package service guards catalog access with the same lock as installation decisions.</summary>
internal sealed class DependencySourceCatalog
{
    private const int MaxSourceSettingsBytes = 32768;
    private static readonly DependencySource[] DefaultSources =
    [
        new("GitHub", DependencySource.GitHubUrl),
        new("PyPI", DependencySource.PyPiUrl) { Kind = DependencySourceKind.PythonIndex },
        new("npm", DependencySource.NpmUrl) { Kind = DependencySourceKind.NpmRegistry }
    ];
    private readonly string _file;
    private DependencySource[] _sources;

    internal string SettingsError { get; } = "";

    internal DependencySourceCatalog(string file, IAppLog log)
    {
        _file = AppPaths.Absolute(file);
        try { _sources = ReadConfiguredSources(_file); }
        catch (Exception ex)
        {
            _sources = DefaultSources;
            SettingsError = "依赖来源配置不可用，原文件已保留：" + ex.Message;
            log.Write(AppLogLevel.Warning, "Packages", SettingsError, ex);
        }
    }

    internal IReadOnlyList<DependencySource> Snapshot() => _sources.ToArray();

    internal static DependencySource[] ReadConfiguredSources(string file)
    {
        PackageFiles.CheckPath(file);
        if (File.Exists(file) && new FileInfo(file).Length > MaxSourceSettingsBytes)
            throw new InvalidDataException("依赖来源配置过大。");
        var settings = new JsonFileStore<SourceSettings>(file, ValidateSources).Load();
        return [.. DefaultSources, .. settings.Sources.Select(source => source with
            { Url = DependencySource.Address(source.Kind, source.Url).AbsoluteUri })];
    }

    internal static DependencySource CreateSource(string name, string address, DependencySourceKind kind)
        => new(name.Trim(), DependencySource.Address(kind, address.Trim()).AbsoluteUri) { Kind = kind };

    internal string? GetAdditionError(DependencySource source) => GetSourcesError(WithAdded(source));

    internal void Add(DependencySource source) => Save(WithAdded(source));

    private SourceSettings WithAdded(DependencySource source)
        => new() { Sources = [.. _sources.Where(s => !s.IsDefault), source] };

    internal void Remove(DependencySource source)
    {
        if (source.IsDefault) throw new InvalidOperationException("默认来源不能删除。");
        Save(new SourceSettings { Sources = _sources.Where(s => !s.IsDefault && s.Url != source.Url).ToArray() });
    }

    private void Save(SourceSettings settings)
    {
        RequireValidSettings();
        PackageFiles.CheckPath(_file);
        if (JsonSerializer.SerializeToUtf8Bytes(settings, JsonOptions.Value).Length > MaxSourceSettingsBytes)
            throw new InvalidDataException("依赖来源配置过大，请缩短地址或减少来源数量。");
        new JsonFileStore<SourceSettings>(_file, ValidateSources).Save(settings);
        _sources = [.. DefaultSources, .. settings.Sources];
    }

    internal bool IsAllowed(DependencySourceKind kind, string source)
        => SettingsError.Length == 0 && Contains(kind, source);

    private bool Contains(DependencySourceKind kind, string source)
        => _sources.Any(s => s.Kind == kind && DependencySource.Address(kind, s.Url).AbsoluteUri == source);

    internal void RequireGitHubSource(string source)
    {
        RequireValidSettings();
        if (!Contains(DependencySourceKind.GitHub, source))
            throw new InvalidOperationException($"请先在依赖来源中添加 {source}。已安装内容仍可离线使用。");
    }

    internal void RequireArchiveSource(PackageDefinition definition)
    {
        if (definition.Archives.Count == 0) return;
        RequireValidSettings();
        if (!_sources.Any(s => s.Kind == definition.SourceKind &&
            DependencySource.Address(s.Kind, s.Url) == definition.SourceUri))
            throw new InvalidOperationException($"请先在依赖来源中添加 {definition.SourceUri}。已安装内容仍可离线使用。");
    }

    private void RequireValidSettings()
    {
        if (SettingsError.Length != 0) throw new InvalidOperationException(SettingsError);
    }

    private static void ValidateSources(SourceSettings settings)
    {
        if (GetSourcesError(settings) is { } error) throw new InvalidDataException(error);
    }

    private static string? GetSourcesError(SourceSettings settings)
    {
        if (settings.Sources is null || settings.Sources.Length > 32) return "依赖来源数量无效。";
        var urls = DefaultSources.Select(s => s.Url).ToHashSet(StringComparer.Ordinal);
        // Existing entries may be named after newly added defaults; keep saved configurations valid.
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "GitHub" };
        foreach (var source in settings.Sources)
        {
            if (source is null || string.IsNullOrWhiteSpace(source.Name) || source.Name.Length > 80 || source.Name.Any(char.IsControl))
                return "依赖来源名称无效。";
            if (!urls.Add(DependencySource.Address(source.Kind, source.Url).AbsoluteUri)) return "该来源地址已添加，无需重复添加。";
            if (!names.Add(source.Name)) return "来源名称已使用，请换一个名称。";
        }
        return null;
    }

    private sealed class SourceSettings : IVersionedSettings
    {
        public int SchemaVersion { get; init; } = 1;
        public DependencySource[] Sources { get; init; } = [];
    }
}

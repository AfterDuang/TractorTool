using TractorTool.Contracts;
using TractorTool.Core.Storage;

namespace TractorTool.Core.Plugins;

// Build a complete directory snapshot before exposing it to navigation or task lookups.
internal sealed class PluginDiscovery
{
    private readonly List<PluginRecord> _records = [];
    internal IReadOnlyList<PluginRecord> Records { get; }
    internal string? DirectoryError { get; private set; }
    internal bool Completed { get; private set; }

    internal PluginDiscovery() => Records = _records.AsReadOnly();

    internal void Scan(AppPaths paths, HostCompatibility compatibility, IAppLog log,
        IReadOnlyCollection<string> disabled, IReadOnlyList<ManagedPlugin>? managed, string? startupError)
    {
        if (startupError is not null) { DirectoryError = startupError; return; }
        try
        {
            ManifestValidator.CheckNoLinks(paths.PluginRoot);
            System.IO.Directory.CreateDirectory(paths.PluginRoot);
            // Report inability to install at the actual AppRoot; never redirect into DataRoot.
            var probe = Path.Combine(paths.PluginRoot, ".write-test-" + Guid.NewGuid().ToString("N"));
            try { using var file = new FileStream(probe, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1, FileOptions.DeleteOnClose); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { DirectoryError = $"插件目录不可写：{paths.PluginRoot}；{ex.Message}"; }
            foreach (var idDirectory in System.IO.Directory.GetDirectories(paths.PluginRoot).Where(p => !Path.GetFileName(p).StartsWith('.')))
            {
                try
                {
                    ManifestValidator.CheckNoLinks(idDirectory);
                    var selection = managed?.FirstOrDefault(p => p.Id.Equals(Path.GetFileName(idDirectory), StringComparison.OrdinalIgnoreCase));
                    if (selection is not null)
                    {
                        if (selection.ActiveVersion is not null)
                        {
                            var versionDirectory = Path.Combine(idDirectory, selection.ActiveVersion);
                            ReadRecord(versionDirectory, selection.Enabled ? [] : [selection.Id], compatibility);
                            if (selection.Error.Length != 0)
                            {
                                if (selection.Pending?.Kind == PluginChangeKind.CleanHistory)
                                    log.Write(AppLogLevel.Error, "Plugins", selection.Id + " · " + selection.Error);
                                else
                                {
                                    _records[^1].State = PluginState.Failed;
                                    _records[^1].Detail = selection.Error;
                                }
                            }
                        }
                    }
                    else foreach (var versionDirectory in System.IO.Directory.GetDirectories(idDirectory)) ReadRecord(versionDirectory, disabled, compatibility);
                }
                catch (Exception ex) { _records.Add(new(idDirectory, null, PluginState.Invalid, ex.Message)); }
            }
            Completed = true;
        }
        catch (Exception ex) { DirectoryError = $"无法访问插件目录 {paths.PluginRoot}：{ex.Message}"; }
        foreach (var group in _records.Where(r => r.Manifest is not null).GroupBy(r => r.Manifest!.Id, StringComparer.OrdinalIgnoreCase).Where(g => g.Count() > 1))
            foreach (var record in group) { record.State = PluginState.Duplicate; record.Detail = "同一 ID 有多个候选版本；M1 不猜测活动版本，请仅保留一个。"; }
    }

    internal void Report(IAppLog log)
    {
        foreach (var record in _records) log.Write(record.State switch
        {
            PluginState.Invalid or PluginState.Duplicate or PluginState.Failed => AppLogLevel.Error,
            PluginState.Incompatible => AppLogLevel.Warning,
            _ => AppLogLevel.Info
        }, "Plugins", record.Summary);
        if (DirectoryError is not null) log.Write(AppLogLevel.Error, "Plugins", DirectoryError);
    }

    private void ReadRecord(string directory, IReadOnlyCollection<string> disabled, HostCompatibility compatibility)
    {
        try
        {
            var manifest = ManifestValidator.Read(directory);
            var issue = compatibility.Check(manifest);
            var isDisabled = disabled.Contains(manifest.Id, StringComparer.OrdinalIgnoreCase);
            _records.Add(new(directory, manifest, isDisabled ? PluginState.Disabled : issue is null ? PluginState.Discovered : PluginState.Incompatible,
                isDisabled ? "已禁用，未执行程序集。" : issue ?? "清单校验通过"));
        }
        catch (Exception ex) { _records.Add(new(directory, null, PluginState.Invalid, ex.Message)); }
    }
}

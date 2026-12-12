namespace TractorTool.Core.Plugins;

public sealed record PluginHistoryCleanup(string PluginId, string Name, string ActiveVersion,
    string? RecoveryVersion, IReadOnlyList<string> Versions);

public sealed partial class PluginManager
{
    public IReadOnlyList<PluginHistoryCleanup> GetHistoryCleanup(IReadOnlyList<PluginRecord> current)
    {
        lock (_gate)
        {
            Check();
            return _state.Plugins.Where(p => CanCleanHistory(p, current)).Select(_installation.PreviewHistoryCleanup)
                .Where(p => p.Versions.Count != 0).ToArray();
        }
    }

    // Queue the exact preview in one save; a late plugin change must not expand the user's consent.
    public string? QueueHistoryCleanup(IReadOnlyList<PluginHistoryCleanup> plan, IReadOnlyList<PluginRecord> current)
    {
        ArgumentNullException.ThrowIfNull(plan);
        lock (_gate)
        {
            Check();
            if (plan.Count == 0) return "没有可清理的历史版本。";
            var plugins = _state.Plugins.ToArray();
            var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var candidate in plan)
            {
                if (candidate is null || !ids.Add(candidate.PluginId)) return "历史版本列表无效，请重新检查。";
                var index = Array.FindIndex(plugins, p => p.Id == candidate.PluginId);
                if (index < 0 || !CanCleanHistory(plugins[index], current)) return "插件状态已变化，请重新检查历史版本。";
                var item = plugins[index];
                var latest = _installation.PreviewHistoryCleanup(item);
                if (latest.ActiveVersion != candidate.ActiveVersion || latest.RecoveryVersion != candidate.RecoveryVersion ||
                    candidate.Versions is null || latest.Versions.Count == 0 || !latest.Versions.SequenceEqual(candidate.Versions))
                    return "历史版本列表已变化，请重新确认后清理。";
                plugins[index] = item with { Pending = new(PluginChangeKind.CleanHistory, Guid.NewGuid().ToString("N"), _paths.DataRoot)
                    { HistoryVersions = latest.Versions, DestructiveStarted = false } };
            }
            SaveState(_state with { Plugins = plugins });
            return null;
        }
    }

    private static bool CanCleanHistory(ManagedPlugin item, IReadOnlyList<PluginRecord> current)
    {
        if (item.ActiveVersion is null || item.Pending is not null || item.AwaitingLoad || item.Error.Length != 0) return false;
        var records = current.Where(p => p.Manifest?.Id.Equals(item.Id, StringComparison.OrdinalIgnoreCase) == true).ToArray();
        return records.Length == 1 && records[0].Manifest!.Version == item.ActiveVersion &&
            records[0].State is PluginState.Loaded or PluginState.Disabled;
    }
}

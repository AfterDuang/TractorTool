using TractorTool.Contracts;
using TractorTool.Core.Packages;
using TractorTool.Core.Plugins;
using TractorTool.Core.Storage;
using TractorTool.UI;

namespace TractorTool.Services;

// Publication uses discovery order even when multiple plugins finish initialization out of order.
internal sealed record ReadyPlugin(PluginRecord Record, IReadOnlyList<RegisteredPage> Pages, int Order);

internal sealed class PluginStartup(AppPaths paths, PluginHost host, PluginManager? manager,
    ExternalPackageService? packages, TrayService? tray, IAppLog log) : IDisposable
{
    private readonly PluginPackageReferences? _references = packages is null ? null : new(paths, manager, packages);
    private volatile bool _stopped;
    internal bool ManagementAvailable { get; private set; } = manager is not null;

    internal async Task<string?> LoadAsync(IReadOnlyCollection<string> disabled, Action<ReadyPlugin> publish)
    {
        await Task.Run(() => Discover(disabled));
        if (_stopped) return null;

        var order = host.Records.Select((record, index) => (record, index)).ToDictionary(x => x.record, x => x.index);
        var pages = new Dictionary<PluginRecord, IReadOnlyList<RegisteredPage>>();
        string? publicationError = null;
        await host.LoadWithResourcesAsync(Register, Publish);
        if (_stopped || manager is null || !ManagementAvailable || !host.DiscoveryCompleted) return publicationError;
        try { await Task.Run(() => manager.RecordLoadResults(host.Records)); }
        catch (Exception ex)
        {
            log.Write("Plugins", "保存插件加载结果失败", ex);
            return "插件已加载，但管理状态保存失败：" + ex.Message;
        }
        return publicationError;

        IAsyncDisposable? Register(PluginRecord record, IPlugin plugin)
        {
            if (_stopped) return null;
            var registry = new PageRegistry(record.Manifest!.Id);
            if (plugin is IPluginUiModule ui) ui.RegisterPages(registry);
            if (_stopped) return null;
            var menu = tray?.Register(record, plugin, () => !_stopped, order[record]);
            if (!_stopped) pages.Add(record, registry.Pages.ToArray());
            return menu;
        }

        void Publish(PluginRecord record)
        {
            if (_stopped) return;
            try { publish(new(record, pages[record], order[record])); }
            catch (Exception ex)
            {
                // Registration is already committed. Persist its result even if an observer fails.
                publicationError = $"{record.Name} 已加载，界面更新失败：" + ex.Message;
                log.Write("Plugins", publicationError, ex);
            }
        }
    }

    private void Discover(IReadOnlyCollection<string> disabled)
    {
        if (_stopped) return;
        if (manager is not null)
        {
            try
            {
                manager.ApplyPending();
                if (!_stopped) host.Discover(disabled, manager.Snapshot);
            }
            catch (Exception ex)
            {
                if (_stopped) return;
                ManagementAvailable = false;
                host.Discover([], startupError: "插件管理启动失败：" + ex.Message);
            }
        }
        if (!_stopped) _references?.SetDiscovered(host.Records, host.DirectoryError);
    }

    public void Dispose()
    {
        _stopped = true;
        _references?.Dispose();
    }
}

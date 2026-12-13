using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace TractorTool.ViewModels;

public sealed record HomePluginCard(PluginCard Plugin, IRelayCommand OpenCommand)
{
    // Synchronize compares records. Snapshot derived text so changes on a reused PluginCard reach the view.
    public string? UnavailableReason { get; } = Plugin.CanOpen ? null : Plugin.IsLoaded ? "未提供工具页面" : Plugin.State;
    public string Hint { get; } = Plugin.Name
        + (string.IsNullOrEmpty(Plugin.Version) ? "" : $" · {Plugin.Version}")
        + (string.IsNullOrEmpty(Plugin.Description) ? "" : $"\n{Plugin.Description}");
    public string AccessibleName => Plugin.CanOpen ? $"打开{Plugin.Name}" : $"{Plugin.Name}，{UnavailableReason}，查看插件";
}

public partial class HomeViewModel(IRelayCommand showPluginsCommand, IRelayCommand showSettingsCommand) : ViewModelBase
{
    public IRelayCommand ShowPluginsCommand { get; } = showPluginsCommand;
    public IRelayCommand ShowSettingsCommand { get; } = showSettingsCommand;

    public ObservableCollection<HomePluginCard> InstalledPlugins { get; } = [];
    [ObservableProperty, NotifyPropertyChangedFor(nameof(IsEmpty))]
    private bool _isLoading = true;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(HasDirectoryError)), NotifyPropertyChangedFor(nameof(IsEmpty))]
    private string? _directoryError;
    [ObservableProperty] private string _summary = "正在加载本地插件…";

    public bool HasDirectoryError => !string.IsNullOrWhiteSpace(DirectoryError);
    public bool IsEmpty => !IsLoading && !HasDirectoryError && InstalledPlugins.Count == 0;

    private HomePluginCard CreateCard(PluginCard plugin) => new(plugin, plugin.OpenCommand ?? ShowPluginsCommand);

    internal void PublishReady(PluginCard plugin, string summary)
    {
        var index = InstalledPlugins.Count(card => card.Plugin.PluginOrder < plugin.PluginOrder);
        InstalledPlugins.Insert(index, CreateCard(plugin));
        Summary = summary;
    }

    internal void Update(IReadOnlyList<PluginCard> plugins, string? directoryError)
    {
        DirectoryError = directoryError;
        var wasEmpty = IsEmpty;
        Synchronize(InstalledPlugins, plugins.Select(CreateCard).ToArray());
        var count = plugins.Count;
        var loaded = plugins.Count(plugin => plugin.IsLoaded);
        Summary = count switch
        {
            0 => "",
            _ when loaded == count => $"{count} 个 · 全部已启用",
            _ => $"{count} 个 · {loaded} 个已启用"
        };
        if (wasEmpty != IsEmpty) OnPropertyChanged(nameof(IsEmpty));
    }
}

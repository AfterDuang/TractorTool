using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace TractorTool.ViewModels;

public sealed record HomePluginCard(PluginCard Plugin, IRelayCommand OpenCommand)
{
    public string ActionText => Plugin.CanOpen ? "打开工具" : "查看插件";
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

    internal void PublishReady(PluginCard plugin, string summary)
    {
        var index = InstalledPlugins.Count(card => card.Plugin.PluginOrder < plugin.PluginOrder);
        InstalledPlugins.Insert(index, new(plugin, plugin.OpenCommand ?? ShowPluginsCommand));
        Summary = summary;
    }

    public void Update(IEnumerable<PluginCard> plugins, string summary, string? directoryError)
    {
        Synchronize(InstalledPlugins, plugins.Select(plugin =>
            new HomePluginCard(plugin, plugin.OpenCommand ?? ShowPluginsCommand)).ToArray());
        Summary = summary;
        DirectoryError = directoryError;
        IsLoading = false;
    }
}

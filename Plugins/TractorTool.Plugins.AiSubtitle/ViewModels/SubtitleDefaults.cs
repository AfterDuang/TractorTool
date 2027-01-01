using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using TractorTool.Contracts;

namespace TractorTool.Plugins.AiSubtitle.ViewModels;

internal sealed partial class SubtitleDefaults : ObservableObject
{
    private sealed record Preferences : IVersionedSettings
    {
        public int SchemaVersion { get; init; } = 1;
        public int Mode { get; init; }
        public int Target { get; init; }
    }

    private readonly PluginContext _context;
    internal Task PendingSave { get; private set; } = Task.CompletedTask;
    [ObservableProperty] private int _mode;
    [ObservableProperty] private int _target;
    [ObservableProperty] private string _error = "";

    internal SubtitleDefaults(PluginContext context)
    {
        _context = context;
        var settings = context.Settings.Load<Preferences>("defaults");
        _mode = settings.Mode;
        _target = settings.Target;
    }

    partial void OnModeChanged(int value) => Save();
    partial void OnTargetChanged(int value) => Save();

    [RelayCommand]
    private void Save()
    {
        if (Mode < 0 || Target < 0) return;
        PendingSave = PersistAsync(PendingSave, new() { Mode = Mode, Target = Target });
    }

    private async Task PersistAsync(Task previous, Preferences snapshot)
    {
        await previous;
        if (snapshot.Mode != Mode || snapshot.Target != Target) return;
        try
        {
            await Task.Run(() => _context.Settings.Save("defaults", snapshot));
            Error = "";
        }
        catch (Exception ex)
        {
            Error = $"未能保存默认选项。{ex.Message}";
            _context.Log.Write(AppLogLevel.Error, _context.PluginId, $"保存字幕默认选项失败（{ex.GetType().Name}）。");
        }
    }
}

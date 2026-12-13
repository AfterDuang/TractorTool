using System.IO.Compression;
using System.Text.Json;
using Avalonia.Controls;
using Avalonia.VisualTree;
using CommunityToolkit.Mvvm.Input;
using TractorTool.Contracts;
using TractorTool.Core.Logging;
using TractorTool.Core.Packages;
using TractorTool.Core.Plugins;
using TractorTool.Core.Processes;
using TractorTool.Core.Storage;
using TractorTool.UI;
using TractorTool.ViewModels;
using TractorTool.Views;

internal static class PluginManagementUiChecks
{
    public static void Run(Action<string, Action> check, Action<Task> pump, string published, string output)
    {
        var compatibility = new HostCompatibility("windows", "win-x64", UiApi.Version, UiApi.AvaloniaVersion);
        AppPaths Paths()
        {
            var root = Path.Combine(output, "management-ui-" + Guid.NewGuid().ToString("N"));
            var paths = new AppPaths(Path.Combine(root, "app"), Path.Combine(root, "profile"));
            paths.EnsureDataDirectories(); return paths;
        }
        PluginManifest Manifest() => new() {
            SchemaVersion = 1, Id = "Checks.Ui", Name = "UI fixture", Version = "1.0.0", EntryAssembly = "Fixture.dll",
            EntryType = "NotExecuted", ApiVersion = "1.0", UiApiVersion = UiApi.Version,
            AvaloniaVersion = UiApi.AvaloniaVersion, SupportedPlatforms = ["windows"] };
        PluginsViewModel Model(AppPaths paths, PluginManager manager, bool? enabled = null, PluginState? state = null)
        {
            var log = new AppLog(paths.LogRoot);
            // Explicit management state fixture; does not load any DLL or claim plugin integration.
            List<PluginRecord> records = [];
            if (enabled is { } active) records.Add(new(Path.Combine(paths.PluginRoot, "Checks.Ui", "1.0.0"),
                Manifest(), state ?? (active ? PluginState.Loaded : PluginState.Disabled), "UI fixture"));
            var vm = new PluginsViewModel(paths, new RelayCommand(() => { }), manager, log);
            vm.Update(records, null, [], []); return vm;
        }
        void Assert(bool value) { if (!value) throw new Exception("Plugin management UI assertion failed"); }
        string Archive(AppPaths paths)
        {
            var file = Path.Combine(paths.DataRoot, "fixture.zip");
            using var zip = ZipFile.Open(file, ZipArchiveMode.Create);
            using (var json = zip.CreateEntry("plugin.json").Open()) JsonSerializer.Serialize(json, Manifest(), JsonOptions.Value);
            zip.CreateEntryFromFile(typeof(IPlugin).Assembly.Location, "Fixture.dll");
            return file;
        }
        async Task ShutdownDuringActivationAsync()
        {
            var paths = Paths();
            var fixture = Directory.GetDirectories(Path.Combine(published, "Plugins", "Test.Independent")).Single();
            var manifest = ManifestValidator.Read(fixture);
            var archive = Path.Combine(paths.DataRoot, "independent.zip");
            ZipFile.CreateFromDirectory(fixture, archive);
            using var manager = new PluginManager(paths, compatibility);
            Assert(manager.QueueInstall(archive, []) is null);
            var log = new AppLog(paths.LogRoot);
            using var http = new HttpClient();
            await using var runner = new ProcessRunner("Shutdown.Check", log, _ => throw new InvalidOperationException("Unexpected process"));
            await using var packages = new ExternalPackageService(paths.PackageRoot, "win-x64", http, runner, log);
            await using var host = new PluginHost(paths, compatibility, log);
            var settings = new SettingsViewModel(paths, new(Path.Combine(paths.ConfigRoot, "settings.json")), new(), log, packages, manager);
            using var vm = new MainViewModel(paths, host, log, settings, () => Task.CompletedTask, manager, packages: packages);
            var beforeCommit = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            using var release = new ManualResetEventSlim();
            var released = false;
            void PauseBeforeCommit()
            {
                // ApplyPending invalidates package references after moving the code and before saving the selection.
                if (beforeCommit.TrySetResult()) released = release.Wait(TimeSpan.FromSeconds(10));
            }
            packages.Changed += PauseBeforeCommit;
            var initialization = vm.InitializeAsync();
            Task shutdown;
            try
            {
                await beforeCommit.Task.WaitAsync(TimeSpan.FromSeconds(5));
                var journal = new JsonFileStore<PluginManagementState>(Path.Combine(paths.PluginRoot, ".management", "state.json")).Load();
                Assert(journal.Plugins.Single() is { ActiveVersion: null, Pending.Kind: PluginChangeKind.Activate });
                Assert(File.Exists(Path.Combine(paths.PluginRoot, manifest.Id, manifest.Version, manifest.EntryAssembly)));
                shutdown = vm.BeginShutdown();
                Assert(!shutdown.IsCompleted);
            }
            finally
            {
                release.Set();
                packages.Changed -= PauseBeforeCommit;
                await initialization;
            }
            await shutdown;
            Assert(released);
            manager.Dispose();
            using var reopened = new PluginManager(paths, compatibility);
            var active = reopened.Snapshot.Single();
            Assert(active.Id == manifest.Id && active.ActiveVersion == manifest.Version && active.Pending is null && active.AwaitingLoad && active.Error.Length == 0);
        }
        check("Shutdown waits for an in-flight activation and leaves a committed version for the next startup",
            () => pump(ShutdownDuringActivationAsync()));
        async Task HomeCatalogAsync()
        {
            var paths = Paths();
            var manifest = Manifest();
            new JsonFileStore<PluginManagementState>(Path.Combine(paths.PluginRoot, ".management", "state.json")).Save(new()
            {
                Plugins = [new() { Id = manifest.Id, Name = manifest.Name }],
                RetainedRemovals = [new(manifest.Id, Guid.NewGuid().ToString("N"))]
            });
            using var manager = new PluginManager(paths, compatibility);
            var log = new AppLog(paths.LogRoot);
            await using var host = new PluginHost(paths, compatibility, log);
            var settings = new SettingsViewModel(paths, new(Path.Combine(paths.ConfigRoot, "settings.json")), new(), log);
            using var vm = new MainViewModel(paths, host, log, settings, () => Task.CompletedTask, manager);
            await vm.InitializeAsync();
            var home = vm.Home;
            var plugins = vm.Plugins;
            var row = plugins.Items.Single();
            plugins.ConfirmAsync = _ => Task.FromResult(true);
            plugins.Search = "no match";
            Assert(plugins.NoMatches && home.InstalledPlugins.Single().UnavailableReason == "已卸载");
            var notifications = 0;
            plugins.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(plugins.NoMatches)) notifications++; };
            List<bool> emptyStates = [];
            home.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(home.IsEmpty)) emptyStates.Add(home.IsEmpty); };

            var archive = Archive(paths);
            await plugins.InstallArchiveAsync(archive);
            var pending = home.InstalledPlugins.Single();
            Assert(ReferenceEquals(pending.Plugin, row) && pending.UnavailableReason == "待安装" &&
                pending.Hint.Contains(manifest.Version) && ReferenceEquals(pending.OpenCommand, vm.ShowPluginsCommand));
            Assert(plugins.NoMatches && notifications == 1);
            await ((IAsyncRelayCommand)row.CancelChangeCommand!).ExecuteAsync(null);
            Assert(home.InstalledPlugins.Single().UnavailableReason == "已卸载");
            await ((IAsyncRelayCommand)row.CleanRetainedFilesCommand!).ExecuteAsync(null);
            Assert(home.IsEmpty && home.Summary.Length == 0 && !plugins.NoMatches);

            await plugins.InstallArchiveAsync(archive);
            Assert(!home.IsEmpty && home.Summary == "1 个 · 0 个已启用" && plugins.NoMatches);
            await ((IAsyncRelayCommand)plugins.Items.Single().CancelChangeCommand!).ExecuteAsync(null);
            Assert(home.IsEmpty && plugins.IsEmpty && emptyStates.SequenceEqual([true, false, true]));
        }
        check("Home tracks unfiltered installs, cancellation and retained file cleanup without restarting",
            () => pump(HomeCatalogAsync()));
        check("Picker and dropped archive both require confirmation and share ZIP validation", () =>
        {
            var paths = Paths(); using var manager = new PluginManager(paths, compatibility);
            var vm = Model(paths, manager); var file = Archive(paths); int confirmations = 0;
            vm.PickArchiveAsync = () => Task.FromResult<string?>(file);
            vm.ConfirmAsync = _ => { confirmations++; return Task.FromResult(false); };
            pump(vm.InstallCommand.ExecuteAsync(null)); pump(vm.InstallArchiveAsync(file));
            Assert(confirmations == 2 && manager.Snapshot.Count == 0);
            vm.ConfirmAsync = _ => Task.FromResult(true);
            pump(vm.InstallArchiveAsync(file));
            Assert(manager.Snapshot.Single().Pending?.Kind == PluginChangeKind.Activate);
            Assert(!Directory.Exists(Path.Combine(paths.PluginRoot, "Checks.Ui")));
            var pending = manager.Snapshot.Single();
            pump(vm.InstallArchiveAsync(file));
            Assert(vm.OperationStatus.Contains("待重启") && manager.Snapshot.Single() == pending && !vm.IsBusy);
            var record = File.ReadAllText(Directory.GetFiles(paths.LogRoot, "*.log").Single());
            Assert(record.Contains("[ERROR]") && record.Contains("待重启") && !record.Contains("InvalidOperationException"));
            pump(vm.BeginShutdown());
        });
        check("Dropped archives reject non-ZIP paths before confirmation", () =>
        {
            var paths = Paths(); using var manager = new PluginManager(paths, compatibility);
            var vm = Model(paths, manager); int confirmations = 0;
            vm.ConfirmAsync = _ => { confirmations++; return Task.FromResult(true); };
            pump(vm.InstallArchiveAsync("relative.zip")); pump(vm.InstallArchiveAsync(Path.Combine(paths.DataRoot, "file.dll")));
            Assert(confirmations == 0 && manager.Snapshot.Count == 0 && vm.HasOperationStatus);
        });
        check("Repeated drop and shutdown cannot enqueue a second install while confirmation is open", () =>
        {
            var paths = Paths(); using var manager = new PluginManager(paths, compatibility);
            var vm = Model(paths, manager); var file = Archive(paths);
            var decision = new TaskCompletionSource<bool>(); int confirmations = 0;
            vm.ConfirmAsync = _ => { confirmations++; return decision.Task; };
            var first = vm.InstallArchiveAsync(file); pump(vm.InstallArchiveAsync(file));
            var stopping = vm.BeginShutdown(); Assert(!stopping.IsCompleted && confirmations == 1);
            decision.SetResult(true); pump(first); pump(stopping); pump(vm.InstallArchiveAsync(file));
            Assert(manager.Snapshot.Count == 0 && !vm.CanInstall);
        });
        foreach (var enabled in new[] { true, false })
            check("Toggle initial binding is inert; direct thumb changes queue and reverse pending " + enabled, () =>
            {
                var paths = Paths(); using var manager = new PluginManager(paths, compatibility);
                var vm = Model(paths, manager, enabled);
                var view = new PluginsView { DataContext = vm }; var window = new Window { Content = view, Width = 900, Height = 700 };
                try
                {
                    window.Show(); window.UpdateLayout();
                    Assert(manager.Snapshot.Count == 0);
                    var card = vm.Items.Single();
                    var collectionChanges = 0;
                    vm.FilteredItems.CollectionChanged += (_, _) => collectionChanges++;
                    var command = (IAsyncRelayCommand)vm.Items.Single().ToggleCommand!;
                    var toggle = view.GetVisualDescendants().OfType<ToggleSwitch>().Single();
                    // Like a thumb drag: bypass Click/Command and change IsChecked directly.
                    toggle.SetCurrentValue(ToggleSwitch.IsCheckedProperty, (bool?)!enabled);
                    pump(command.ExecutionTask ?? throw new Exception("Thumb did not enqueue operation")); window.UpdateLayout();
                    Assert(manager.Snapshot.Single().Pending?.Kind == (enabled ? PluginChangeKind.Disable : PluginChangeKind.Enable));
                    Assert(vm.Items.Single().RequestedEnabled == !enabled && !vm.Items.Single().CanManage);
                    Assert(ReferenceEquals(card, vm.Items.Single()) && collectionChanges == 0);
                    Assert(ReferenceEquals(toggle, view.GetVisualDescendants().OfType<ToggleSwitch>().Single()));
                    command = (IAsyncRelayCommand)vm.Items.Single().ToggleCommand!;
                    view.GetVisualDescendants().OfType<ToggleSwitch>().Single().SetCurrentValue(ToggleSwitch.IsCheckedProperty, (bool?)enabled);
                    pump(command.ExecutionTask ?? throw new Exception("Reverse thumb did not cancel operation"));
                    Assert(manager.Snapshot.Single().Pending is null && vm.Items.Single().RequestedEnabled == enabled);
                    window.UpdateLayout();
                    Assert(ReferenceEquals(toggle, view.GetVisualDescendants().OfType<ToggleSwitch>().Single()) && collectionChanges == 0);
                }
                finally { window.Close(); }
            });
        check("Toggle write failure restores checked state without falsely scheduling a change", () =>
        {
            var paths = Paths(); using var manager = new PluginManager(paths, compatibility);
            var vm = Model(paths, manager, true);
            Directory.CreateDirectory(Path.Combine(paths.PluginRoot, ".management", "state.json")); // Isolated write obstacle.
            var view = new PluginsView { DataContext = vm }; var window = new Window { Content = view, Width = 900, Height = 700 };
            try
            {
                window.Show(); window.UpdateLayout(); var command = (IAsyncRelayCommand)vm.Items.Single().ToggleCommand!;
                var toggle = view.GetVisualDescendants().OfType<ToggleSwitch>().Single();
                toggle.SetCurrentValue(ToggleSwitch.IsCheckedProperty, false);
                pump(command.ExecutionTask ?? throw new Exception("No write attempted")); window.UpdateLayout();
                Assert(manager.Snapshot.Count == 0 && vm.OperationStatus.Contains("失败") && vm.Items.Single().RequestedEnabled);
                Assert(view.GetVisualDescendants().OfType<ToggleSwitch>().Single().IsChecked == true);
                Assert(ReferenceEquals(toggle, view.GetVisualDescendants().OfType<ToggleSwitch>().Single()));
            }
            finally { window.Close(); }
        });
        check("A failed display state does not replace the installation's stored enabled preference", () =>
        {
            var paths = Paths(); using var manager = new PluginManager(paths, compatibility);
            var vm = Model(paths, manager, true);
            pump(((IAsyncRelayCommand)vm.Items.Single().ToggleCommand!).ExecuteAsync(null));
            manager.ApplyPending(); Assert(!manager.Snapshot.Single().Enabled);
            vm = Model(paths, manager, true, PluginState.Failed);
            Assert(!vm.Items.Single().RequestedEnabled);
            pump(((IAsyncRelayCommand)vm.Items.Single().ToggleCommand!).ExecuteAsync(null));
            Assert(manager.Snapshot.Single().Pending?.Kind == PluginChangeKind.Enable);
        });
        check("Filtering retains matching rows and same-ID version conflicts remain distinct", () =>
        {
            var paths = Paths();
            PluginRecord[] records = [
                new(Path.Combine(paths.PluginRoot, "Checks.Ui", "1.0.0"), Manifest(), PluginState.Duplicate, "duplicate"),
                new(Path.Combine(paths.PluginRoot, "Checks.Ui", "2.0.0"), Manifest() with { Version = "2.0.0" }, PluginState.Duplicate, "duplicate")];
            var vm = new PluginsViewModel(paths, new RelayCommand(() => { }));
            vm.Update(records, null, [], []);
            var cards = vm.Items.ToArray(); var changes = 0;
            vm.FilteredItems.CollectionChanged += (_, _) => changes++;
            vm.Search = "fixture"; vm.Update(records, null, [], []);
            Assert(changes == 0 && vm.Items.SequenceEqual(cards) && !ReferenceEquals(cards[0], cards[1]));
            vm.Search = "no match"; Assert(vm.NoMatches && vm.FilteredItems.Count == 0);
            vm.Search = ""; Assert(!vm.NoMatches && vm.FilteredItems.SequenceEqual(cards));
        });
    }
}

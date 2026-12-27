using System.IO.Compression;
using System.Reflection;
using System.Runtime.ExceptionServices;
using System.Text;
using System.Text.Json;
using TractorTool.Contracts;
using TractorTool.Contracts.Processes;
using TractorTool.Core.Logging;
using TractorTool.Core.Packages;
using TractorTool.Core.Plugins;
using TractorTool.Core.Storage;

internal static class PluginManagementChecks
{
    public static void Run(string root, Action<string, Action> check)
    {
        var compatibility = new HostCompatibility("windows", "win-x64", "1.2", "12.1.2");
        AppPaths Paths()
        {
            var test = Path.Combine(root, "management-" + Guid.NewGuid().ToString("N"));
            var paths = new AppPaths(Path.Combine(test, "app"), Path.Combine(test, "profile"));
            paths.EnsureDataDirectories();
            return paths;
        }
        PluginManifest Manifest(string version = "1.0.0", string id = "Checks.Management") => new()
        {
            SchemaVersion = 1, Id = id, Name = "Management fixture", Version = version,
            EntryAssembly = "Fixture.dll", EntryType = "NotExecuted",
            ApiVersion = "1.0", UiApiVersion = "1.2", AvaloniaVersion = "12.1.2", SupportedPlatforms = ["windows"]
        };
        // A real managed PE is used for package inspection only. These checks never claim to load a plugin.
        string Zip(AppPaths paths, PluginManifest? manifest = null, Action<ZipArchive>? extra = null, bool includeDll = true)
        {
            var zip = Path.Combine(paths.DataRoot, Guid.NewGuid().ToString("N") + ".zip");
            using var archive = ZipFile.Open(zip, ZipArchiveMode.Create);
            using (var file = archive.CreateEntry("plugin.json").Open()) JsonSerializer.Serialize(file, manifest ?? Manifest(), JsonOptions.Value);
            if (includeDll) archive.CreateEntryFromFile(typeof(IPlugin).Assembly.Location, "Fixture.dll");
            extra?.Invoke(archive);
            return zip;
        }
        void Install(PluginManager manager, AppPaths paths)
        {
            Assert(manager.QueueInstall(Zip(paths), []) is null); manager.ApplyPending();
            // State-machine fixture outcome, not a DLL-load integration test.
            manager.RecordLoadResults([new PluginRecord(Path.Combine(paths.PluginRoot, "Checks.Management", "1.0.0"), Manifest(), PluginState.Loaded, "State fixture")]);
        }
        void Activate(PluginManager manager, AppPaths paths, PluginManifest manifest)
        {
            Assert(manager.QueueInstall(Zip(paths, manifest), []) is null);
            manager.ApplyPending();
            manager.RecordLoadResults([new(Path.Combine(paths.PluginRoot, manifest.Id, manifest.Version), manifest,
                PluginState.Loaded, "State fixture")]);
            Assert(manager.Snapshot.Single(p => p.Id == manifest.Id) is { Pending: null, AwaitingLoad: false, Error: "" });
        }
        // Explicit state-machine outcomes, not executed or loaded fixture assemblies.
        PluginRecord[] Records(PluginManager manager, AppPaths paths) => manager.Snapshot
            .Where(p => p.ActiveVersion is not null).Select(p => new PluginRecord(
                Path.Combine(paths.PluginRoot, p.Id, p.ActiveVersion!), Manifest(p.ActiveVersion!, p.Id),
                p.Enabled ? PluginState.Loaded : PluginState.Disabled, "State fixture")).ToArray();
        check("History cleanup removes obsolete code but retains current code, data, snapshots and packages", () =>
        {
            var paths = Paths(); using var manager = new PluginManager(paths, compatibility); Install(manager, paths);
            var data = paths.GetPluginDataDirectory("Checks.Management"); Directory.CreateDirectory(data);
            var dataFile = Path.Combine(data, "keep.txt"); File.WriteAllText(dataFile, "user data");
            Activate(manager, paths, Manifest("2.0.0"));
            Activate(manager, paths, Manifest("3.0.0"));
            var code = Path.Combine(paths.PluginRoot, "Checks.Management");
            // Retired plugins remain owned even when today's host would reject their SDK declaration.
            File.WriteAllText(Path.Combine(code, "1.0.0", "plugin.json"),
                JsonSerializer.Serialize(Manifest() with { ApiVersion = "99.0" }, JsonOptions.Value));
            var unknown = Path.Combine(code, "7.0.0"); Directory.CreateDirectory(unknown);
            var unknownFile = Path.Combine(unknown, "keep.txt"); File.WriteAllText(unknownFile, "unclaimed directory");
            var packageFile = Path.Combine(paths.PackageRoot, "keep.txt"); File.WriteAllText(packageFile, "dependency data");
            var backups = Directory.GetFiles(Path.Combine(paths.DataRoot, "Data", ".plugin-backups"), "*", SearchOption.AllDirectories)
                .ToDictionary(p => p, File.ReadAllBytes);
            Assert(backups.Count != 0);
            var preview = manager.GetHistoryCleanup(Records(manager, paths));
            Assert(preview.Single().Versions.SequenceEqual(new[] { "1.0.0", "2.0.0" }));
            Assert(manager.QueueHistoryCleanup(preview, Records(manager, paths)) is null);
            Assert(Directory.Exists(Path.Combine(code, "1.0.0")) && Directory.Exists(Path.Combine(code, "2.0.0")));
            manager.ApplyPending();
            Assert(manager.Snapshot.Single() is { ActiveVersion: "3.0.0", Pending: null, Recovery: null, Error: "" });
            Assert(!Directory.Exists(Path.Combine(code, "1.0.0")) && !Directory.Exists(Path.Combine(code, "2.0.0")));
            Assert(File.Exists(Path.Combine(code, "3.0.0", "Fixture.dll")) && manager.GetHistoryCleanup(Records(manager, paths)).Count == 0);
            Assert(File.ReadAllText(dataFile) == "user data" && File.ReadAllText(packageFile) == "dependency data");
            Assert(File.ReadAllText(unknownFile) == "unclaimed directory");
            Assert(backups.All(p => File.ReadAllBytes(p.Key).SequenceEqual(p.Value)));
        });
        foreach (var missing in new[] { "directory", "manifest" })
            check("History cleanup releases a manually deleted recovery " + missing + " and rebuilds all dependency references", () =>
        {
            var paths = Paths(); using var manager = new PluginManager(paths, compatibility);
            var old = Manifest() with { ApiVersion = "1.2", Dependencies = [new("Old.Tool", "1.0.0")] };
            var active = Manifest("2.0.0") with { ApiVersion = "1.2", Dependencies = [new("Current.Tool", "1.0.0")] };
            Activate(manager, paths, old); Activate(manager, paths, active);
            using var http = new HttpClient();
            var packages = new ExternalPackageService(paths.PackageRoot, "win-x64", http, new NoProcesses(), new AppLog(paths.LogRoot));
            try
            {
                using var references = new PluginPackageReferences(paths, manager, packages);
                PluginRecord[] discovered = [new(Path.Combine(paths.PluginRoot, active.Id, active.Version), active, PluginState.Loaded, "State fixture")];
                references.SetDiscovered(discovered, null);
                Assert(packages.ReferenceError == "" && packages.GetPackages().Count == 2);
                var oldDirectory = Path.Combine(paths.PluginRoot, old.Id, old.Version);
                if (missing == "directory") Directory.Delete(oldDirectory, recursive: true);
                else File.Delete(Path.Combine(oldDirectory, "plugin.json"));
                var missingReads = 0;
                void OnFirstChance(object? sender, FirstChanceExceptionEventArgs args)
                {
                    if (args.Exception is FileNotFoundException or DirectoryNotFoundException &&
                        args.Exception.Message.Contains(oldDirectory, StringComparison.OrdinalIgnoreCase))
                        Interlocked.Increment(ref missingReads);
                }
                AppDomain.CurrentDomain.FirstChanceException += OnFirstChance;
                try
                {
                    references.SetDiscovered(discovered, null);
                    Assert(packages.ReferenceError.Contains(Path.Combine(oldDirectory, "plugin.json"), StringComparison.Ordinal) &&
                        packages.Python.Error.Length != 0 && packages.Node.Error.Length != 0);
                    Assert(manager.QueueHistoryCleanup(manager.GetHistoryCleanup(Records(manager, paths)), Records(manager, paths)) is null);
                    Assert(packages.ReferenceError.Length != 0 && packages.Python.Error.Length != 0 && packages.Node.Error.Length != 0);
                    manager.CancelPending(active.Id);
                    Assert(manager.Snapshot.Single().Recovery?.Version == old.Version && packages.ReferenceError.Length != 0);
                    Assert(manager.QueueHistoryCleanup(manager.GetHistoryCleanup(Records(manager, paths)), Records(manager, paths)) is null);
                    manager.ApplyPending();
                    Assert(missingReads == 0);
                }
                finally { AppDomain.CurrentDomain.FirstChanceException -= OnFirstChance; }
                Assert(manager.Snapshot.Single() is { ActiveVersion: "2.0.0", Recovery: null, Pending: null, Error: "" });
                Assert(!Directory.Exists(oldDirectory) && File.Exists(Path.Combine(discovered[0].Directory, "Fixture.dll")));
                Assert(packages.ReferenceError == "" && packages.Python.Error == "" && packages.Node.Error == "");
                Assert(packages.GetPackages().Single().Package.Id == "Current.Tool");
            }
            finally { packages.DisposeAsync().AsTask().GetAwaiter().GetResult(); }
        });
        foreach (var changed in new[] { "pending request", "active version", "history list" })
            check("History cleanup rejects the whole preview after another plugin changes its " + changed, () =>
        {
            var paths = Paths(); using var manager = new PluginManager(paths, compatibility);
            foreach (var id in new[] { "Checks.First", "Checks.Second" })
            {
                Activate(manager, paths, Manifest(id: id));
                Activate(manager, paths, Manifest("2.0.0", id));
            }
            var preview = manager.GetHistoryCleanup(Records(manager, paths)).OrderBy(p => p.PluginId).ToArray();
            if (changed == "pending request") Assert(manager.QueueChange("Checks.Second", PluginChangeKind.Disable, []) is null);
            else if (changed == "active version") Activate(manager, paths, Manifest("3.0.0", "Checks.Second"));
            else ZipFile.ExtractToDirectory(Zip(paths, Manifest("0.9.0", "Checks.Second")),
                Path.Combine(paths.PluginRoot, "Checks.Second", "0.9.0"));
            var before = manager.Snapshot.ToArray();
            Assert(manager.QueueHistoryCleanup(preview, Records(manager, paths)) is not null);
            Assert(manager.Snapshot.SequenceEqual(before) && manager.Snapshot.Single(p => p.Id == "Checks.First").Pending is null);
            Assert(new JsonFileStore<PluginManagementState>(Path.Combine(paths.PluginRoot, ".management", "state.json"))
                .Load().Plugins.SequenceEqual(before));
            Assert(File.Exists(Path.Combine(paths.PluginRoot, "Checks.First", "1.0.0", "Fixture.dll")));
        });
        check("History cleanup can be cancelled before startup without dropping its recovery record", () =>
        {
            var paths = Paths(); using var manager = new PluginManager(paths, compatibility); Install(manager, paths);
            Activate(manager, paths, Manifest("2.0.0"));
            var before = manager.Snapshot.Single();
            Assert(manager.QueueHistoryCleanup(manager.GetHistoryCleanup(Records(manager, paths)), Records(manager, paths)) is null);
            Assert(manager.GetHistoryCleanup(Records(manager, paths)).Count == 0);
            manager.CancelPending(before.Id);
            Assert(manager.Snapshot.Single() == before && manager.GetHistoryCleanup(Records(manager, paths)).Count == 1);
            Assert(File.Exists(Path.Combine(paths.PluginRoot, before.Id, "1.0.0", "Fixture.dll")));
        });
        foreach (var failedState in new[] { PluginState.Failed, PluginState.Invalid, PluginState.Discovered, PluginState.Incompatible })
            check("History cleanup excludes the current session's " + failedState + " plugin and rejects an earlier preview", () =>
        {
            var paths = Paths(); using var manager = new PluginManager(paths, compatibility); Install(manager, paths);
            Activate(manager, paths, Manifest("2.0.0"));
            var loaded = Records(manager, paths).Single();
            var preview = manager.GetHistoryCleanup([loaded]);
            Assert(preview.Count == 1);
            PluginRecord[] current = [new(loaded.Directory, loaded.Manifest, failedState, "Current-session fixture")];
            manager.RecordLoadResults(current);
            Assert(manager.Snapshot.Single() is { AwaitingLoad: false, Error: "" });
            Assert(manager.GetHistoryCleanup(current).Count == 0 && manager.QueueHistoryCleanup(preview, current) is not null);
            Assert(manager.Snapshot.Single().Pending is null);
        });
        check("History cleanup requires one unambiguous current record for the selected version", () =>
        {
            var paths = Paths(); using var manager = new PluginManager(paths, compatibility); Install(manager, paths);
            Activate(manager, paths, Manifest("2.0.0"));
            var loaded = Records(manager, paths).Single();
            var preview = manager.GetHistoryCleanup([loaded]);
            PluginRecord[] duplicates = [loaded, new(loaded.Directory + "-duplicate", loaded.Manifest, PluginState.Loaded, "Duplicate fixture")];
            Assert(manager.GetHistoryCleanup(duplicates).Count == 0 && manager.QueueHistoryCleanup(preview, duplicates) is not null);
            PluginRecord[] stale = [new(Path.Combine(paths.PluginRoot, "Checks.Management", "1.0.0"), Manifest(), PluginState.Loaded, "Old session fixture")];
            Assert(manager.GetHistoryCleanup(stale).Count == 0 && manager.QueueHistoryCleanup(preview, stale) is not null);
            Assert(manager.Snapshot.Single().Pending is null);
        });
        if (OperatingSystem.IsWindows())
            check("History cleanup resumes an interrupted move and a locked deletion without allowing cancellation", () =>
        {
            var paths = Paths(); ManagedPlugin queued;
            using (var manager = new PluginManager(paths, compatibility))
            {
                Install(manager, paths); Activate(manager, paths, Manifest("2.0.0")); Activate(manager, paths, Manifest("3.0.0"));
                Assert(manager.QueueHistoryCleanup(manager.GetHistoryCleanup(Records(manager, paths)), Records(manager, paths)) is null);
                queued = manager.Snapshot.Single();
            }
            var store = new JsonFileStore<PluginManagementState>(Path.Combine(paths.PluginRoot, ".management", "state.json"), PluginManagementState.Validate);
            store.Save(store.Load() with { Plugins = [queued with { Pending = queued.Pending! with { DestructiveStarted = true } }] });
            var trash = Path.Combine(paths.PluginRoot, ".management", "removed", queued.Pending!.Token);
            Directory.CreateDirectory(trash);
            Directory.Move(Path.Combine(paths.PluginRoot, queued.Id, "1.0.0"), Path.Combine(trash, "1.0.0"));
            using (var busy = new FileStream(Path.Combine(trash, "1.0.0", "Fixture.dll"), FileMode.Open, FileAccess.Read, FileShare.Read))
            using (var resumed = new PluginManager(paths, compatibility))
            {
                resumed.ApplyPending();
                Assert(resumed.Snapshot.Single() is { Pending.DestructiveStarted: true, Error.Length: > 0 });
                Assert(resumed.Snapshot.Single().Recovery == queued.Recovery);
                Reject<InvalidOperationException>(() => resumed.CancelPending(queued.Id));
                Assert(File.Exists(Path.Combine(paths.PluginRoot, queued.Id, "3.0.0", "Fixture.dll")));
                var log = new AppLog(paths.LogRoot);
                var host = new PluginHost(paths, compatibility, log);
                host.Discover([], resumed.Snapshot);
                Assert(host.Records.Single() is { State: PluginState.Discovered, Manifest.Version: "3.0.0" });
                Assert(log.Snapshot().Entries.Any(e => e.Level == AppLogLevel.Error && e.Source == "Plugins"));
            }
            using var completed = new PluginManager(paths, compatibility);
            completed.ApplyPending();
            Assert(completed.Snapshot.Single() is { ActiveVersion: "3.0.0", Pending: null, Recovery: null, Error: "" });
            Assert(!Directory.Exists(trash) && completed.GetHistoryCleanup(Records(completed, paths)).Count == 0);
        });
        check("History cleanup preserves unlisted trash contents and keeps a retryable request", () =>
        {
            var paths = Paths(); using var manager = new PluginManager(paths, compatibility); Install(manager, paths);
            Activate(manager, paths, Manifest("2.0.0"));
            Assert(manager.QueueHistoryCleanup(manager.GetHistoryCleanup(Records(manager, paths)), Records(manager, paths)) is null);
            var item = manager.Snapshot.Single();
            var trash = Path.Combine(paths.PluginRoot, ".management", "removed", item.Pending!.Token);
            var foreign = Path.Combine(trash, "not-in-the-preview"); Directory.CreateDirectory(foreign);
            var evidence = Path.Combine(foreign, "keep.txt"); File.WriteAllText(evidence, "unclaimed data");
            manager.ApplyPending();
            Assert(manager.Snapshot.Single() is { Pending.DestructiveStarted: true, Error.Length: > 0 });
            Assert(File.ReadAllText(evidence) == "unclaimed data" && manager.Snapshot.Single().Recovery == item.Recovery);
            Assert(File.Exists(Path.Combine(paths.PluginRoot, item.Id, "2.0.0", "Fixture.dll")));
            Directory.Delete(foreign, recursive: true); // Remove only the fixture obstruction, then retry.
            manager.ApplyPending();
            Assert(manager.Snapshot.Single() is { Pending: null, Recovery: null, Error: "" } && !Directory.Exists(trash));
        });
        check("Data reset preserves an interrupted history cleanup until its code trash is removed", () =>
        {
            var paths = Paths(); ManagedPlugin queued;
            using (var manager = new PluginManager(paths, compatibility))
            {
                Install(manager, paths); Activate(manager, paths, Manifest("2.0.0"));
                Assert(manager.QueueHistoryCleanup(manager.GetHistoryCleanup(Records(manager, paths)), Records(manager, paths)) is null);
                queued = manager.Snapshot.Single();
            }
            var request = queued.Pending! with { DestructiveStarted = true };
            var store = new JsonFileStore<PluginManagementState>(Path.Combine(paths.PluginRoot, ".management", "state.json"), PluginManagementState.Validate);
            store.Save(store.Load() with { Plugins = [queued with { Pending = request }] });
            var trash = Path.Combine(paths.PluginRoot, ".management", "removed", request.Token);
            Directory.CreateDirectory(trash);
            Directory.Move(Path.Combine(paths.PluginRoot, queued.Id, "1.0.0"), Path.Combine(trash, "1.0.0"));
            Directory.Delete(paths.DataRoot, recursive: true); // Isolated fixture, including the former recovery snapshot.
            using var resumed = new PluginManager(paths, compatibility);
            resumed.DiscardDataRootState(paths.DataRoot);
            var pending = resumed.Snapshot.Single().Pending;
            Assert(pending is { Kind: PluginChangeKind.CleanHistory, DestructiveStarted: true } &&
                pending.Token == request.Token && pending.HistoryVersions!.SequenceEqual(request.HistoryVersions!));
            Assert(resumed.Snapshot.Single().Recovery is null && Directory.Exists(trash));
            resumed.ApplyPending();
            Assert(resumed.Snapshot.Single() is { ActiveVersion: "2.0.0", Pending: null, Recovery: null, Error: "" });
            Assert(!Directory.Exists(trash) && !Directory.Exists(paths.DataRoot));
            Assert(File.Exists(Path.Combine(paths.PluginRoot, queued.Id, "2.0.0", "Fixture.dll")));
        });
        foreach (var invalid in new[] { new[] { "2.0.0" }, new[] { "1.0.0", "1.0.0" }, new[] { "../1.0.0" }, Array.Empty<string>() })
            check("History cleanup rejects unsafe persisted versions: " + string.Join(",", invalid), () =>
        {
            var paths = Paths();
            using (var manager = new PluginManager(paths, compatibility))
            {
                Install(manager, paths); Activate(manager, paths, Manifest("2.0.0"));
                Assert(manager.QueueHistoryCleanup(manager.GetHistoryCleanup(Records(manager, paths)), Records(manager, paths)) is null);
            }
            var store = new JsonFileStore<PluginManagementState>(Path.Combine(paths.PluginRoot, ".management", "state.json"));
            var state = store.Load(); var item = state.Plugins.Single();
            store.Save(state with { Plugins = [item with { Pending = item.Pending! with { HistoryVersions = invalid } }] });
            Reject<InvalidDataException>(() => { using var rejected = new PluginManager(paths, compatibility); });
            Assert(File.Exists(Path.Combine(paths.PluginRoot, item.Id, "2.0.0", "Fixture.dll")));
            Assert(File.Exists(Path.Combine(paths.PluginRoot, item.Id, "1.0.0", "Fixture.dll")));
        });
        check("History cleanup refuses an old directory whose manifest belongs to another plugin", () =>
        {
            var paths = Paths(); using var manager = new PluginManager(paths, compatibility); Install(manager, paths);
            Activate(manager, paths, Manifest("2.0.0"));
            var oldManifest = Path.Combine(paths.PluginRoot, "Checks.Management", "1.0.0", "plugin.json");
            File.WriteAllText(oldManifest, JsonSerializer.Serialize(Manifest(id: "Checks.Foreign"), JsonOptions.Value));
            Reject<InvalidDataException>(() => manager.GetHistoryCleanup(Records(manager, paths)));
            Assert(manager.Snapshot.Single().Pending is null && File.Exists(oldManifest));
        });
        check("History cleanup accepts the host's case-insensitive JSON property names and UTF-16 manifests", () =>
        {
            var paths = Paths(); using var manager = new PluginManager(paths, compatibility); Install(manager, paths);
            Activate(manager, paths, Manifest("2.0.0"));
            Assert(manager.QueueChange("Checks.Management", PluginChangeKind.Disable, []) is null); manager.ApplyPending();
            foreach (var version in new[] { "1.0.0", "2.0.0" })
            {
                var json = JsonSerializer.Serialize(Manifest(version), JsonOptions.Value)
                    .Replace("\"id\":", "\"Id\":").Replace("\"version\":", "\"Version\":");
                File.WriteAllText(Path.Combine(paths.PluginRoot, "Checks.Management", version, "plugin.json"), json, Encoding.Unicode);
            }
            var current = Records(manager, paths);
            Assert(current.Single().State == PluginState.Disabled);
            Assert(manager.QueueHistoryCleanup(manager.GetHistoryCleanup(current), current) is null);
            manager.ApplyPending();
            Assert(manager.Snapshot.Single() is { Enabled: false, ActiveVersion: "2.0.0", Recovery: null, Pending: null, Error: "" });
            var host = new PluginHost(paths, compatibility, new AppLog(paths.LogRoot));
            host.Discover([], manager.Snapshot);
            Assert(host.Records.Single().State == PluginState.Disabled);
        });
        check("History cleanup rejects duplicate JSON ownership properties without deleting either version", () =>
        {
            var paths = Paths(); using var manager = new PluginManager(paths, compatibility); Install(manager, paths);
            Activate(manager, paths, Manifest("2.0.0"));
            var old = Path.Combine(paths.PluginRoot, "Checks.Management", "1.0.0", "plugin.json");
            var json = JsonSerializer.Serialize(Manifest(), JsonOptions.Value).Insert(1, "\"id\":\"Checks.Foreign\",");
            File.WriteAllText(old, json);
            Reject<InvalidDataException>(() => manager.GetHistoryCleanup(Records(manager, paths)));
            Assert(manager.Snapshot.Single().Pending is null && File.ReadAllText(old) == json);
            Assert(File.Exists(Path.Combine(paths.PluginRoot, "Checks.Management", "2.0.0", "Fixture.dll")));
        });
        check("Management stages package until next startup", () =>
        {
            var paths = Paths(); using var manager = new PluginManager(paths, compatibility);
            Assert(manager.QueueInstall(Zip(paths), []) is null); var entry = manager.Snapshot.Single();
            Assert(entry.ActiveVersion is null && entry.Pending?.Version == "1.0.0");
            Assert(!Directory.Exists(Path.Combine(paths.PluginRoot, entry.Id)));
            manager.ApplyPending();
            Assert(manager.Snapshot.Single().ActiveVersion == "1.0.0");
            Assert(File.Exists(Path.Combine(paths.PluginRoot, entry.Id, "1.0.0", "Fixture.dll")));
        });
        check("Management observer failures preserve committed staging and notify remaining observers", () =>
        {
            var paths = Paths(); using var manager = new PluginManager(paths, compatibility);
            var notifications = 0;
            Subscribe(manager, "StateChanged", () => throw new IOException("observer fixture"));
            Subscribe(manager, "StateChanged", () => notifications++);
            Assert(manager.QueueInstall(Zip(paths), []) is null);
            var pending = manager.Snapshot.Single().Pending!;
            Assert(File.Exists(Path.Combine(paths.PluginRoot, ".management", "staging", pending.Token, "Checks.Management", "1.0.0", "Fixture.dll")));
            Assert(notifications == 1 && manager.StateNotificationError.Contains("observer fixture"));
            manager.ApplyPending();
            Assert(manager.Snapshot.Single() is { ActiveVersion: "1.0.0", Pending: null, Error: "" });
            Assert(notifications == 2);
            var persisted = new JsonFileStore<PluginManagementState>(Path.Combine(paths.PluginRoot, ".management", "state.json")).Load();
            Assert(persisted.Plugins.Single() == manager.Snapshot.Single());
        });
        check("Management safety invalidation failure aborts a queued install", () =>
        {
            var paths = Paths(); using var manager = new PluginManager(paths, compatibility);
            Subscribe(manager, "StateChanging", () => throw new IOException("invalidation fixture"));
            Reject<IOException>(() => manager.QueueInstall(Zip(paths), []));
            Assert(manager.Snapshot.Count == 0 && !File.Exists(Path.Combine(paths.PluginRoot, ".management", "state.json")));
            Assert(!Directory.EnumerateFiles(Path.Combine(paths.PluginRoot, ".management", "staging"), "*", SearchOption.AllDirectories).Any());
        });
        foreach (var kind in new[] { PluginChangeKind.Uninstall, PluginChangeKind.CleanHistory, PluginChangeKind.Rollback })
            check($"Management {kind} persists a failed phase commit before retrying on restart", () =>
        {
            var paths = Paths();
            const string id = "Checks.Management";
            var settings = Path.Combine(paths.GetPluginDataDirectory(id), "settings.txt");
            ManagedPlugin failed;
            using (var manager = new PluginManager(paths, compatibility))
            {
                Install(manager, paths);
                Directory.CreateDirectory(paths.GetPluginDataDirectory(id));
                File.WriteAllText(settings, "old");
                Activate(manager, paths, Manifest("2.0.0"));
                File.WriteAllText(settings, "current");
                var records = Records(manager, paths);
                var conflict = kind == PluginChangeKind.CleanHistory
                    ? manager.QueueHistoryCleanup(manager.GetHistoryCleanup(records), records)
                    : manager.QueueChange(id, kind, records);
                Assert(conflict is null);
                var blockFirstCommit = true;
                Subscribe(manager, "StateChanging", () =>
                {
                    if (!blockFirstCommit) return;
                    blockFirstCommit = false;
                    throw new IOException("phase commit blocked");
                });

                manager.ApplyPending();
                failed = manager.Snapshot.Single();
                Assert(failed.Pending is { DestructiveStarted: false } && failed.Error.Contains("phase commit blocked"));
            }
            var code = Path.Combine(paths.PluginRoot, id);
            Assert(File.Exists(Path.Combine(code, "1.0.0", "Fixture.dll")) && File.Exists(Path.Combine(code, "2.0.0", "Fixture.dll")));
            Assert(File.ReadAllText(settings) == "current");

            using var reopened = new PluginManager(paths, compatibility);
            var persisted = reopened.Snapshot.Single();
            Assert(persisted.ActiveVersion == "2.0.0" && persisted.Recovery == failed.Recovery && persisted.Error == failed.Error);
            Assert(persisted.Pending is { DestructiveStarted: false } pending && pending.Token == failed.Pending!.Token && pending.Kind == kind);
            reopened.ApplyPending();
            var completed = reopened.Snapshot.Single();
            Assert(completed.Pending is null && completed.Error.Length == 0);
            Assert(File.ReadAllText(settings) == (kind == PluginChangeKind.Rollback ? "old" : "current"));
            Assert(kind switch
            {
                PluginChangeKind.Uninstall => completed.ActiveVersion is null && completed.Recovery == failed.Recovery,
                PluginChangeKind.CleanHistory => completed is { ActiveVersion: "2.0.0", Recovery: null },
                PluginChangeKind.Rollback => completed is { ActiveVersion: "1.0.0", Recovery: null },
                _ => false
            });
            if (kind == PluginChangeKind.Uninstall) Assert(!Directory.Exists(code));
            else
            {
                Assert(File.Exists(Path.Combine(code, "2.0.0", "Fixture.dll")));
                Assert(Directory.Exists(Path.Combine(code, "1.0.0")) == (kind == PluginChangeKind.Rollback));
            }
        });
        check("Missing management primary never restores an older backup or enables disabled plugins", () =>
        {
            var paths = Paths(); ManagedPlugin disabled;
            using (var manager = new PluginManager(paths, compatibility))
            {
                Install(manager, paths);
                Assert(manager.QueueChange("Checks.Management", PluginChangeKind.Disable, []) is null);
                manager.ApplyPending(); disabled = manager.Snapshot.Single();
            }
            var state = Path.Combine(paths.PluginRoot, ".management", "state.json");
            var backup = File.ReadAllText(state + ".bak");
            File.Move(state, state + ".retained");
            Reject<InvalidDataException>(() => { using var rejected = new PluginManager(paths, compatibility); });
            Assert(!File.Exists(state) && File.ReadAllText(state + ".bak") == backup);
            File.Move(state + ".retained", state);
            using var reopened = new PluginManager(paths, compatibility);
            Assert(reopened.Snapshot.Single() == disabled && !disabled.Enabled);
        });
        foreach (var field in new[] { "name", "error", "retainedRemovals" })
            check("Management rejects persisted null " + field + " without rewriting state", () =>
        {
            var paths = Paths();
            using (var manager = new PluginManager(paths, compatibility)) Install(manager, paths);
            var state = Path.Combine(paths.PluginRoot, ".management", "state.json");
            var json = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(state))!;
            if (field == "retainedRemovals") json[field] = null;
            else json["plugins"]![0]![field] = null;
            var invalid = json.ToJsonString(); File.WriteAllText(state, invalid);
            Reject<InvalidDataException>(() => { using var rejected = new PluginManager(paths, compatibility); });
            Assert(File.ReadAllText(state) == invalid);
        });
        check("A corrupt rollback snapshot can be cancelled before data exchange without discarding recovery", () =>
        {
            var paths = Paths(); using var manager = new PluginManager(paths, compatibility); Install(manager, paths);
            var data = paths.GetPluginDataDirectory("Checks.Management"); Directory.CreateDirectory(data);
            File.WriteAllText(Path.Combine(data, "keep.txt"), "original");
            Assert(manager.QueueInstall(Zip(paths, Manifest("2.0.0")), []) is null); manager.ApplyPending();
            manager.RecordLoadResults([new PluginRecord("fixture", Manifest("2.0.0"), PluginState.Loaded, "fixture")]);
            File.WriteAllText(Path.Combine(data, "keep.txt"), "current");
            var recovery = manager.Snapshot.Single().Recovery!;
            File.WriteAllText(Path.Combine(paths.DataRoot, "Data", ".plugin-backups", recovery.Token, "saved", "keep.txt"), "damaged");
            Assert(manager.QueueChange("Checks.Management", PluginChangeKind.Rollback, []) is null); manager.ApplyPending();
            Assert(manager.Snapshot.Single().Pending is { DestructiveStarted: false } && manager.Snapshot.Single().Error.Length != 0);
            manager.CancelPending("Checks.Management");
            Assert(manager.Snapshot.Single() is { ActiveVersion: "2.0.0", Pending: null, Error: "" });
            Assert(manager.Snapshot.Single().Recovery == recovery && File.ReadAllText(Path.Combine(data, "keep.txt")) == "current");
        });
        check("A partially exchanged rollback cannot cancel but can uninstall while retaining its recovery data", () =>
        {
            var paths = Paths(); PluginRecovery recovery;
            var data = paths.GetPluginDataDirectory("Checks.Management");
            using (var manager = new PluginManager(paths, compatibility))
            {
                Install(manager, paths); Directory.CreateDirectory(data); File.WriteAllText(Path.Combine(data, "keep.txt"), "original");
                Assert(manager.QueueInstall(Zip(paths, Manifest("2.0.0")), []) is null); manager.ApplyPending();
                manager.RecordLoadResults([new PluginRecord("fixture", Manifest("2.0.0"), PluginState.Loaded, "fixture")]);
                Assert(manager.QueueChange("Checks.Management", PluginChangeKind.Rollback, []) is null);
                var item = manager.Snapshot.Single(); recovery = item.Recovery!;
                var root = Path.Combine(paths.DataRoot, "Data", ".plugin-backups", recovery.Token);
                File.WriteAllText(Path.Combine(data, "keep.txt"), "current");
                Directory.Move(data, Path.Combine(root, "before-rollback"));
                Directory.CreateDirectory(Path.Combine(root, "restore"));
                File.WriteAllText(Path.Combine(root, "restore-ready"), "");
                new JsonFileStore<PluginManagementState>(Path.Combine(paths.PluginRoot, ".management", "state.json")).Save(new()
                    { Plugins = [item with { Pending = item.Pending! with { DestructiveStarted = true }, Error = "interrupted fixture" }] });
            }
            using var reopened = new PluginManager(paths, compatibility);
            Reject<InvalidOperationException>(() => reopened.CancelPending("Checks.Management"));
            Assert(reopened.QueueChange("Checks.Management", PluginChangeKind.Uninstall, []) is null);
            Reject<InvalidOperationException>(() => reopened.CancelPending("Checks.Management"));
            reopened.ApplyPending();
            Assert(reopened.Snapshot.Single() is { ActiveVersion: null, Pending: null, Error: "" });
            Assert(reopened.Snapshot.Single().Recovery == recovery && !Directory.Exists(Path.Combine(paths.PluginRoot, "Checks.Management")));
            Assert(File.ReadAllText(Path.Combine(paths.DataRoot, "Data", ".plugin-backups", recovery.Token, "before-rollback", "keep.txt")) == "current");
            var snapshot = Path.Combine(paths.DataRoot, "Data", ".plugin-backups", recovery.Token, "snapshot.json");
            File.WriteAllText(snapshot, "damaged archival metadata");
            var migration = new DataRootMigration(paths);
            Assert(migration.Queue(paths.DataRoot + "-moved", reopened) is null);
            var moved = migration.ApplyAtStartup(reopened, null, default); using var lease = moved.TargetLease;
            Assert(moved.Error is null && reopened.Snapshot.Single().Recovery!.DataRoot == moved.Paths.DataRoot);
            Assert(File.ReadAllText(Path.Combine(moved.Paths.DataRoot, "Data", ".plugin-backups", recovery.Token, "snapshot.json")) == "damaged archival metadata");
            Assert(File.ReadAllText(Path.Combine(moved.Paths.DataRoot, "Data", ".plugin-backups", recovery.Token, "before-rollback", "keep.txt")) == "current");
            Assert(reopened.QueueInstall(Zip(moved.Paths, Manifest("3.0.0")), []) is null); reopened.ApplyPending();
            Assert(reopened.Snapshot.Single() is { ActiveVersion: "3.0.0", Recovery: null });
            Assert(File.ReadAllText(Path.Combine(moved.Paths.DataRoot, "Data", ".plugin-backups", recovery.Token, "before-rollback", "keep.txt")) == "current");
        });
        check("Legacy failed rollback without phase evidence remains protected", () =>
        {
            var paths = Paths();
            using (var manager = new PluginManager(paths, compatibility))
            {
                Install(manager, paths);
                Assert(manager.QueueInstall(Zip(paths, Manifest("2.0.0")), []) is null); manager.ApplyPending();
                var item = manager.Snapshot.Single();
                new JsonFileStore<PluginManagementState>(Path.Combine(paths.PluginRoot, ".management", "state.json")).Save(new()
                    { Plugins = [item with { Pending = new(PluginChangeKind.Rollback, Guid.NewGuid().ToString("N"), paths.DataRoot), Error = "legacy failure" }] });
            }
            using var reopened = new PluginManager(paths, compatibility);
            Reject<InvalidOperationException>(() => reopened.CancelPending("Checks.Management"));
            Assert(reopened.Snapshot.Single().Pending is not null);
        });
        foreach (var damage in new[] { "missing before move", "missing after marker", "changed work" })
            check("Rollback rejects " + damage + " without switching code or displacing current data", () =>
        {
            var paths = Paths();
            var data = paths.GetPluginDataDirectory("Checks.Management");
            PluginRecovery recovery;
            using (var manager = new PluginManager(paths, compatibility))
            {
                Install(manager, paths); Directory.CreateDirectory(data); File.WriteAllText(Path.Combine(data, "keep.txt"), "original");
                Assert(manager.QueueInstall(Zip(paths, Manifest("2.0.0")), []) is null); manager.ApplyPending();
                manager.RecordLoadResults([new PluginRecord("fixture", Manifest("2.0.0"), PluginState.Loaded, "fixture")]);
                File.WriteAllText(Path.Combine(data, "keep.txt"), "current");
                Assert(manager.QueueChange("Checks.Management", PluginChangeKind.Rollback, []) is null);
                var item = manager.Snapshot.Single(); recovery = item.Recovery!;
                var root = Path.Combine(paths.DataRoot, "Data", ".plugin-backups", recovery.Token);
                File.WriteAllText(Path.Combine(root, "restore-ready"), "");
                if (damage == "changed work")
                {
                    Directory.CreateDirectory(Path.Combine(root, "restore"));
                    File.WriteAllText(Path.Combine(root, "restore", "keep.txt"), "damaged");
                }
                if (damage == "missing after marker")
                    new JsonFileStore<PluginManagementState>(Path.Combine(paths.PluginRoot, ".management", "state.json")).Save(new()
                        { Plugins = [item with { Pending = item.Pending! with { DestructiveStarted = true } }] });
            }
            using var reopened = new PluginManager(paths, compatibility); reopened.ApplyPending();
            Assert(reopened.Snapshot.Single() is { ActiveVersion: "2.0.0", Pending.Kind: PluginChangeKind.Rollback });
            Assert(reopened.Snapshot.Single().Error.Length != 0 && File.ReadAllText(Path.Combine(data, "keep.txt")) == "current");
            Assert(!Directory.Exists(Path.Combine(paths.DataRoot, "Data", ".plugin-backups", recovery.Token, "before-rollback")));
        });
        check("Rollback resumes after verified data exchange before the final state save", () =>
        {
            var paths = Paths(); var data = paths.GetPluginDataDirectory("Checks.Management"); PluginRecovery recovery;
            using (var manager = new PluginManager(paths, compatibility))
            {
                Install(manager, paths); Directory.CreateDirectory(data); File.WriteAllText(Path.Combine(data, "keep.txt"), "original");
                Assert(manager.QueueInstall(Zip(paths, Manifest("2.0.0")), []) is null); manager.ApplyPending();
                manager.RecordLoadResults([new PluginRecord("fixture", Manifest("2.0.0"), PluginState.Loaded, "fixture")]);
                Assert(manager.QueueChange("Checks.Management", PluginChangeKind.Rollback, []) is null);
                var item = manager.Snapshot.Single(); recovery = item.Recovery!;
                var root = Path.Combine(paths.DataRoot, "Data", ".plugin-backups", recovery.Token);
                File.WriteAllText(Path.Combine(data, "keep.txt"), "current");
                Directory.Move(data, Path.Combine(root, "before-rollback"));
                Directory.CreateDirectory(data); File.Copy(Path.Combine(root, "saved", "keep.txt"), Path.Combine(data, "keep.txt"));
                File.WriteAllText(Path.Combine(root, "restore-ready"), "");
                new JsonFileStore<PluginManagementState>(Path.Combine(paths.PluginRoot, ".management", "state.json")).Save(new()
                    { Plugins = [item with { Pending = item.Pending! with { DestructiveStarted = true } }] });
            }
            using var reopened = new PluginManager(paths, compatibility); reopened.ApplyPending();
            Assert(reopened.Snapshot.Single() is { ActiveVersion: "1.0.0", Pending: null, Error: "" });
            Assert(File.ReadAllText(Path.Combine(data, "keep.txt")) == "original");
            Assert(File.ReadAllText(Path.Combine(paths.DataRoot, "Data", ".plugin-backups", recovery.Token, "before-rollback", "keep.txt")) == "current");
        });
        check("Deferred uninstall preserves residual ownership across restart and cleanup leaves data untouched", () =>
        {
            var paths = Paths(); string trash;
            using (var manager = new PluginManager(paths, compatibility))
            {
                Install(manager, paths);
                var data = paths.GetPluginDataDirectory("Checks.Management"); Directory.CreateDirectory(data);
                File.WriteAllText(Path.Combine(data, "keep.txt"), "user data");
                Assert(manager.QueueChange("Checks.Management", PluginChangeKind.Uninstall, []) is null);
                var item = manager.Snapshot.Single();
                trash = Path.Combine(paths.PluginRoot, ".management", "removed", item.Pending!.Token);
                Directory.CreateDirectory(Path.GetDirectoryName(trash)!);
                Directory.Move(Path.Combine(paths.PluginRoot, item.Id), trash);
                new JsonFileStore<PluginManagementState>(Path.Combine(paths.PluginRoot, ".management", "state.json")).Save(new()
                    { Plugins = [item with { Pending = item.Pending with { DestructiveStarted = true }, Error = "cleanup failure fixture" }] });
            }
            using (var reopened = new PluginManager(paths, compatibility))
            {
                reopened.CompleteUninstallKeepingFiles("Checks.Management");
                Assert(reopened.Snapshot.Single() is { ActiveVersion: null, Pending: null, Error: "" });
                Assert(reopened.RetainedRemovals.Single().PluginId == "Checks.Management" && reopened.DataMigrationBlockReason is null);
                Assert(File.Exists(Path.Combine(trash, "1.0.0", "Fixture.dll")));
            }
            using var final = new PluginManager(paths, compatibility);
            Assert(final.RetainedRemovals.Single().Token == Path.GetFileName(trash));
            final.DiscardDataRootState(paths.DataRoot);
            Assert(final.RetainedRemovals.Single().Token == Path.GetFileName(trash));
            var migration = new DataRootMigration(paths);
            Assert(migration.Queue(paths.DataRoot + "-moved", final) is null);
            var moved = migration.ApplyAtStartup(final, null, default); using var lease = moved.TargetLease;
            Assert(moved.Error is null && final.RetainedRemovals.Single().Token == Path.GetFileName(trash));
            var host = new PluginHost(paths, compatibility, new AppLog(paths.LogRoot)); host.Discover([], final.Snapshot);
            Assert(host.Records.Count == 0);
            if (OperatingSystem.IsWindows())
            {
                using var busy = new FileStream(Path.Combine(trash, "1.0.0", "Fixture.dll"), FileMode.Open, FileAccess.Read, FileShare.Read);
                Reject<IOException>(() => final.CleanRetainedFiles("Checks.Management"));
                Assert(final.RetainedRemovals.Count == 1);
            }
            final.CleanRetainedFiles("Checks.Management");
            Assert(final.RetainedRemovals.Count == 0 && !Directory.Exists(trash));
            Assert(File.ReadAllText(Path.Combine(moved.Paths.GetPluginDataDirectory("Checks.Management"), "keep.txt")) == "user data");
        });
        check("Failed uninstall cannot be finalized while discoverable code remains", () =>
        {
            var paths = Paths();
            using (var manager = new PluginManager(paths, compatibility))
            {
                Install(manager, paths); Assert(manager.QueueChange("Checks.Management", PluginChangeKind.Uninstall, []) is null);
                var item = manager.Snapshot.Single();
                new JsonFileStore<PluginManagementState>(Path.Combine(paths.PluginRoot, ".management", "state.json")).Save(new()
                    { Plugins = [item with { Error = "move failure fixture" }] });
            }
            using var reopened = new PluginManager(paths, compatibility);
            Reject<IOException>(() => reopened.CompleteUninstallKeepingFiles("Checks.Management"));
            reopened.CancelPending("Checks.Management");
            Assert(reopened.Snapshot.Single() is { ActiveVersion: "1.0.0", Pending: null });
        });
        check("Unstarted uninstall can be cancelled for an incompatible or damaged plugin", () =>
        {
            var paths = Paths();
            using (var manager = new PluginManager(paths, compatibility))
            {
                Install(manager, paths); Assert(manager.QueueChange("Checks.Management", PluginChangeKind.Uninstall, []) is null);
            }
            File.WriteAllText(Path.Combine(paths.PluginRoot, "Checks.Management", "1.0.0", "plugin.json"), "damaged manifest fixture");
            using var upgraded = new PluginManager(paths, compatibility with { AvaloniaVersion = "12.1.6" });
            upgraded.CancelPending("Checks.Management");
            Assert(upgraded.Snapshot.Single() is { ActiveVersion: "1.0.0", Pending: null });
        });
        check("Management pending conflicts return a reason without changing the queued request or staging", () =>
        {
            var paths = Paths(); using var manager = new PluginManager(paths, compatibility);
            Assert(manager.QueueInstall(Zip(paths), []) is null);
            var before = manager.Snapshot.Single();
            Assert(manager.QueueInstall(Zip(paths, Manifest("2.0.0")), [])?.Contains("待重启") == true);
            Assert(manager.QueueChange(before.Id, PluginChangeKind.Uninstall, [])?.Contains("待重启") == true);
            Assert(manager.Snapshot.Single() == before);
            var staging = Path.Combine(paths.PluginRoot, ".management", "staging");
            Assert(Directory.GetDirectories(staging).Select(Path.GetFileName).SequenceEqual([before.Pending!.Token]));
        });
        check("Management accepts private Avalonia extensions only with the new UI contract", () =>
        {
            var paths = Paths();
            using var manager = new PluginManager(paths, compatibility with { UiApiVersion = "1.6" });
            void Extension(ZipArchive zip) => zip.CreateEntry("lib/Avalonia.Example.dll");
            Reject<InvalidDataException>(() => manager.QueueInstall(Zip(paths, Manifest() with { UiApiVersion = "1.5" }, Extension), []));
            var current = Manifest() with { UiApiVersion = "1.6" };
            Reject<InvalidDataException>(() => manager.QueueInstall(Zip(paths, current, zip => zip.CreateEntry("lib/TRACTORTOOL.UI.DLL")), []));
            Assert(manager.QueueInstall(Zip(paths, current, Extension), []) is null);
        });
        check("Management installation lock spans profiles", () =>
        {
            var paths = Paths(); using var manager = new PluginManager(paths, compatibility);
            var other = new AppPaths(paths.AppRoot, Path.Combine(paths.DataRoot, "other"));
            Reject<IOException>(() => new PluginManager(other, compatibility));
        });
        check("Management cancellation removes only its staging", () =>
        {
            var paths = Paths(); using var manager = new PluginManager(paths, compatibility);
            Assert(manager.QueueInstall(Zip(paths), []) is null); var entry = manager.Snapshot.Single();
            var stage = Path.Combine(paths.PluginRoot, ".management", "staging", entry.Pending!.Token);
            manager.CancelPending(entry.Id);
            Assert(manager.Snapshot.Single().Pending is null && !Directory.Exists(stage));
            manager.ApplyPending(); Assert(!Directory.Exists(Path.Combine(paths.PluginRoot, entry.Id)));
        });
        check("Missing data root discards its transactions while retaining installed selections and other profiles", () =>
        {
            var paths = Paths();
            ManagedPlugin staged, moved;
            using (var manager = new PluginManager(paths, compatibility))
            {
                Assert(manager.QueueInstall(Zip(paths), []) is null);
                staged = manager.Snapshot.Single();
                Assert(manager.QueueInstall(Zip(paths, Manifest(id: "Checks.Moved")), []) is null);
                moved = manager.Snapshot.Single(p => p.Id == "Checks.Moved");
            }
            var stage = Path.Combine(paths.PluginRoot, ".management", "staging", staged.Pending!.Token);
            var movedStage = Path.Combine(paths.PluginRoot, ".management", "staging", moved.Pending!.Token);
            var movedCode = Path.Combine(paths.PluginRoot, moved.Id, "1.0.0");
            Directory.CreateDirectory(Path.GetDirectoryName(movedCode)!);
            Directory.Move(Path.Combine(movedStage, moved.Id, "1.0.0"), movedCode);
            var recovery = new ManagedPlugin
            {
                Id = "Checks.Recovery", ActiveVersion = "2.0.0", Enabled = false, AwaitingLoad = true, Error = "old load failure",
                Recovery = new("1.0.0", Guid.NewGuid().ToString("N"), paths.DataRoot, true),
                Pending = new(PluginChangeKind.Rollback, Guid.NewGuid().ToString("N"), paths.DataRoot)
            };
            var removed = new ManagedPlugin { Id = "Checks.Removed", Enabled = false };
            var other = new ManagedPlugin
            {
                Id = "Checks.Other", ActiveVersion = "1.0.0", Error = "other profile failure",
                Pending = new(PluginChangeKind.Disable, Guid.NewGuid().ToString("N"), paths.DataRoot + "-other")
            };
            var store = new JsonFileStore<PluginManagementState>(Path.Combine(paths.PluginRoot, ".management", "state.json"), PluginManagementState.Validate);
            store.Save(new() { Plugins = [staged, moved, recovery, removed, other] });
            using var reset = new PluginManager(paths, compatibility);
            var discardedRoot = OperatingSystem.IsWindows() ? paths.DataRoot.ToUpperInvariant() : paths.DataRoot;
            reset.DiscardDataRootState(discardedRoot);
            reset.DiscardDataRootState(discardedRoot);
            Assert(reset.Snapshot.Single(p => p.Id == recovery.Id) == (recovery with { Pending = null, Recovery = null, AwaitingLoad = false, Error = "" }));
            Assert(reset.Snapshot.Single(p => p.Id == removed.Id) == removed);
            Assert(reset.Snapshot.Single(p => p.Id == other.Id) == other);
            Assert(reset.Snapshot.Single(p => p.Id == staged.Id).Pending is null && !Directory.Exists(stage));
            Assert(reset.Snapshot.Single(p => p.Id == moved.Id).Pending is null && !Directory.Exists(movedStage));
            Assert(!Directory.Exists(movedCode));
            Assert(store.Load().Plugins.SequenceEqual(reset.Snapshot));
        });
        foreach (var update in new[] { false, true })
            check("Factory reset cleans a moved " + (update ? "update" : "first installation") + " and allows reinstall", () =>
        {
            var paths = Paths();
            var custom = new AppPaths(paths.AppRoot, paths.BootstrapRoot, paths.DataRoot + "-custom");
            custom.EnsureDataDirectories();
            var manifest = Manifest(update ? "2.0.0" : "1.0.0");
            var target = Path.Combine(paths.PluginRoot, manifest.Id, manifest.Version);
            using (var manager = new PluginManager(custom, compatibility))
            {
                if (update) Install(manager, custom);
                Assert(manager.QueueInstall(Zip(custom, manifest), []) is null);
                var request = manager.Snapshot.Single().Pending!;
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                Directory.Move(Path.Combine(paths.PluginRoot, ".management", "staging", request.Token, manifest.Id, manifest.Version), target);
            }
            new JsonFileStore<BootstrapSettings>(paths.BootstrapFile).Save(new() { DataRoot = custom.DataRoot });
            Directory.Delete(custom.DataRoot, recursive: true); // Isolated fixture only.
            using var resetManager = new PluginManager(paths, compatibility);
            var reset = AppPaths.Open(paths.BootstrapRoot);
            reset.CompleteDataReset(resetManager.DiscardDataRootState);
            Assert(!Directory.Exists(target) && resetManager.Snapshot.Single().Pending is null);
            Assert(resetManager.Snapshot.Single().ActiveVersion == (update ? "1.0.0" : null));
            if (update) Assert(File.Exists(Path.Combine(paths.PluginRoot, manifest.Id, "1.0.0", "Fixture.dll")));
            Assert(resetManager.QueueInstall(Zip(paths, manifest), []) is null);
            resetManager.ApplyPending();
            var host = new PluginHost(paths, compatibility, new AppLog(paths.LogRoot));
            host.Discover([], resetManager.Snapshot);
            Assert(host.Records.Single().Manifest?.Version == manifest.Version && host.Records.Single().State == PluginState.Discovered);
        });
        foreach (var cancelRequest in new[] { false, true })
            check((cancelRequest ? "Cancellation" : "Data reset") + " retains changed moved code and its request until safe cleanup", () =>
        {
            var paths = Paths(); using var manager = new PluginManager(paths, compatibility);
            Assert(manager.QueueInstall(Zip(paths), []) is null);
            var item = manager.Snapshot.Single();
            var target = Path.Combine(paths.PluginRoot, item.Id, item.Pending!.Version!);
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            Directory.Move(Path.Combine(paths.PluginRoot, ".management", "staging", item.Pending.Token, item.Id, item.Pending.Version!), target);
            var foreign = Path.Combine(target, "changed.txt"); File.WriteAllText(foreign, "do not delete");
            void Clean() { if (cancelRequest) manager.CancelPending(item.Id); else manager.DiscardDataRootState(paths.DataRoot); }
            Reject<InvalidDataException>(Clean);
            Assert(manager.Snapshot.Single() == item && File.ReadAllText(foreign) == "do not delete");
            Assert(new JsonFileStore<PluginManagementState>(Path.Combine(paths.PluginRoot, ".management", "state.json")).Load().Plugins.Single() == item);
            File.Delete(foreign);
            Clean();
            Assert(!Directory.Exists(target) && manager.Snapshot.Single().Pending is null);
            Assert(manager.QueueInstall(Zip(paths), []) is null);
        });
        foreach (var cancelRequest in new[] { false, true })
        if (OperatingSystem.IsWindows()) check((cancelRequest ? "Cancellation" : "Data reset") + " retries partial staging cleanup before clearing its request", () =>
        {
            var paths = Paths(); using var manager = new PluginManager(paths, compatibility);
            Assert(manager.QueueInstall(Zip(paths), []) is null);
            var item = manager.Snapshot.Single();
            var staged = Path.Combine(paths.PluginRoot, ".management", "staging", item.Pending!.Token);
            var package = Path.Combine(staged, item.Id, item.Pending.Version!);
            File.Delete(Path.Combine(package, "plugin.json")); // Simulate interruption partway through staged deletion.
            void Clean() { if (cancelRequest) manager.CancelPending(item.Id); else manager.DiscardDataRootState(paths.DataRoot); }
            using (var locked = new FileStream(Path.Combine(package, "Fixture.dll"), FileMode.Open, FileAccess.Read, FileShare.Read))
                Reject<IOException>(Clean);
            Assert(manager.Snapshot.Single() == item);
            Clean();
            Assert(!Directory.Exists(staged) && manager.Snapshot.Single().Pending is null);
        });
        foreach (var cancelRequest in new[] { false, true })
            check((cancelRequest ? "Cancellation" : "Data reset") + " retains its request when staging is occupied by a file", () =>
        {
            var paths = Paths(); using var manager = new PluginManager(paths, compatibility);
            Assert(manager.QueueInstall(Zip(paths), []) is null);
            var item = manager.Snapshot.Single();
            var staged = Path.Combine(paths.PluginRoot, ".management", "staging", item.Pending!.Token);
            var saved = staged + "-saved";
            Directory.Move(staged, saved);
            File.WriteAllText(staged, "conflicting file");
            void Clean() { if (cancelRequest) manager.CancelPending(item.Id); else manager.DiscardDataRootState(paths.DataRoot); }
            Reject<InvalidDataException>(Clean);
            Assert(manager.Snapshot.Single() == item && File.ReadAllText(staged) == "conflicting file");
            File.Delete(staged);
            Directory.Move(saved, staged);
            Clean();
            Assert(!Directory.Exists(staged) && manager.Snapshot.Single().Pending is null);
        });
        check("Factory reset retires recovery records for both discarded data roots only", () =>
        {
            var paths = Paths();
            var missing = paths.DataRoot + "-deleted";
            var current = new ManagedPlugin { Id = "Checks.Deleted", ActiveVersion = "2.0.0", Enabled = false,
                Recovery = new("1.0.0", Guid.NewGuid().ToString("N"), missing, true) };
            var stale = current with { Id = "Checks.Default", Recovery = current.Recovery! with { DataRoot = paths.DataRoot } };
            var other = current with { Id = "Checks.Other", Recovery = current.Recovery! with { DataRoot = missing + "-other" } };
            var store = new JsonFileStore<PluginManagementState>(Path.Combine(paths.PluginRoot, ".management", "state.json"), PluginManagementState.Validate);
            store.Save(new() { Plugins = [current, stale, other] });
            new JsonFileStore<BootstrapSettings>(paths.BootstrapFile).Save(new() { DataRoot = missing });
            using var manager = new PluginManager(paths, compatibility);
            var reset = AppPaths.Open(paths.BootstrapRoot);
            reset.CompleteDataReset(manager.DiscardDataRootState);
            Assert(manager.Snapshot.Single(p => p.Id == current.Id) == (current with { Recovery = null }));
            Assert(manager.Snapshot.Single(p => p.Id == stale.Id) == (stale with { Recovery = null }));
            Assert(manager.Snapshot.Single(p => p.Id == other.Id) == other);
            Assert(new JsonFileStore<BootstrapSettings>(paths.BootstrapFile).Load().DataRoot is null);
        });
        foreach (var failPointer in new[] { false, true })
        if (OperatingSystem.IsWindows()) check("Exchanged rollback survives failed reset " + (failPointer ? "pointer save" : "cleanup") + " and restoration of the old root", () =>
        {
            var paths = Paths();
            var custom = new AppPaths(paths.AppRoot, paths.BootstrapRoot, paths.DataRoot + "-custom");
            custom.EnsureDataDirectories();
            var data = custom.GetPluginDataDirectory("Checks.Management");
            var state = new JsonFileStore<PluginManagementState>(Path.Combine(paths.PluginRoot, ".management", "state.json"), PluginManagementState.Validate);
            ManagedPlugin interrupted;
            using (var manager = new PluginManager(custom, compatibility))
            {
                Install(manager, custom); Directory.CreateDirectory(data); File.WriteAllText(Path.Combine(data, "keep.txt"), "original");
                Assert(manager.QueueInstall(Zip(custom, Manifest("2.0.0")), []) is null); manager.ApplyPending();
                manager.RecordLoadResults([new PluginRecord("fixture", Manifest("2.0.0"), PluginState.Loaded, "fixture")]);
                Assert(manager.QueueChange("Checks.Management", PluginChangeKind.Rollback, []) is null);
                var item = manager.Snapshot.Single();
                var recovery = Path.Combine(custom.DataRoot, "Data", ".plugin-backups", item.Recovery!.Token);
                File.WriteAllText(Path.Combine(data, "keep.txt"), "current");
                Directory.Move(data, Path.Combine(recovery, "before-rollback"));
                Directory.CreateDirectory(data); File.Copy(Path.Combine(recovery, "saved", "keep.txt"), Path.Combine(data, "keep.txt"));
                File.WriteAllText(Path.Combine(recovery, "restore-ready"), "");
                interrupted = item with { Pending = item.Pending! with { DestructiveStarted = true }, Error = "interrupted rollback fixture" };
                state.Save(new() { Plugins = [interrupted] });
            }
            var before = File.ReadAllBytes(state.FilePath);
            var savedRoot = custom.DataRoot + "-saved";
            Directory.Move(custom.DataRoot, savedRoot);
            var pointer = new JsonFileStore<BootstrapSettings>(paths.BootstrapFile, BootstrapSettings.Validate);
            pointer.Save(new() { DataRoot = custom.DataRoot });
            var stale = Path.Combine(paths.ConfigRoot, "locked.txt"); File.WriteAllText(stale, "stale default data");
            var reset = AppPaths.Open(paths.BootstrapRoot);
            using (var manager = new PluginManager(paths, compatibility))
            {
                using (var locked = new FileStream(failPointer ? paths.BootstrapFile : stale, FileMode.Open, FileAccess.Read, FileShare.Read))
                    Reject<IOException>(() => reset.CompleteDataReset(manager.DiscardDataRootState));
                Assert(pointer.Load() is { DataReset: null } original && original.DataRoot == custom.DataRoot);
                Assert(manager.Snapshot.Single() == interrupted && state.Load().Plugins.Single() == interrupted &&
                    File.ReadAllBytes(state.FilePath).SequenceEqual(before));
            }
            Directory.Move(savedRoot, custom.DataRoot);
            var reopened = AppPaths.Open(paths.BootstrapRoot);
            Assert(reopened.MissingDataRoot is null && reopened.DataRoot == custom.DataRoot);
            using var resumed = new PluginManager(custom, compatibility); resumed.ApplyPending();
            Assert(resumed.Snapshot.Single() is { ActiveVersion: "1.0.0", Pending: null, Error: "" });
            Assert(File.ReadAllText(Path.Combine(data, "keep.txt")) == "original");
            Assert(File.ReadAllText(Path.Combine(custom.DataRoot, "Data", ".plugin-backups", interrupted.Recovery!.Token,
                "before-rollback", "keep.txt")) == "current");
        });
        foreach (var reopen in new[] { false, true })
        check("Committed data reset resumes " + (reopen ? "after reopening" : "on the same paths") + " without clearing new default data or returning to the old root", () =>
        {
            var paths = Paths();
            var custom = new AppPaths(paths.AppRoot, paths.BootstrapRoot, paths.DataRoot + "-custom");
            custom.EnsureDataDirectories(); File.WriteAllText(Path.Combine(custom.DataRoot, "keep.txt"), "restored old data");
            var current = new ManagedPlugin { Id = "Checks.Deleted", ActiveVersion = "2.0.0", AwaitingLoad = true,
                Recovery = new("1.0.0", Guid.NewGuid().ToString("N"), custom.DataRoot, true),
                Pending = new(PluginChangeKind.Rollback, Guid.NewGuid().ToString("N"), custom.DataRoot) { DestructiveStarted = true },
                Error = "interrupted rollback fixture" };
            var stale = current with { Id = "Checks.Default", Recovery = current.Recovery! with { DataRoot = paths.DataRoot },
                Pending = current.Pending! with { DataRoot = paths.DataRoot } };
            var other = current with { Id = "Checks.Other", Recovery = current.Recovery! with { DataRoot = custom.DataRoot + "-other" },
                Pending = current.Pending! with { DataRoot = custom.DataRoot + "-other" } };
            var state = new JsonFileStore<PluginManagementState>(Path.Combine(paths.PluginRoot, ".management", "state.json"), PluginManagementState.Validate);
            state.Save(new() { Plugins = [current, stale, other] });
            var pointer = new JsonFileStore<BootstrapSettings>(paths.BootstrapFile, BootstrapSettings.Validate);
            pointer.Save(new() { DataRoot = custom.DataRoot });
            var savedRoot = custom.DataRoot + "-saved"; Directory.Move(custom.DataRoot, savedRoot);
            var reset = AppPaths.Open(paths.BootstrapRoot);
            using (var manager = new PluginManager(paths, compatibility))
            {
                var calls = 0;
                Reject<IOException>(() => reset.CompleteDataReset(discarded =>
                {
                    if (++calls == 2) throw new IOException("fixture second discard failure");
                    manager.DiscardDataRootState(discarded);
                }));
                Assert(calls == 2 && pointer.Load() is { DataRoot: null } committed &&
                    committed.DataReset == new DataResetRequest(custom.DataRoot, reset.AppRoot));
                Assert(manager.Snapshot.Single(p => p.Id == current.Id) == (current with { Pending = null, Recovery = null, AwaitingLoad = false, Error = "" }));
                Assert(manager.Snapshot.Single(p => p.Id == stale.Id) == stale);
            }
            Reject<InvalidOperationException>(reset.EnsureDataDirectories);
            Directory.Move(savedRoot, custom.DataRoot);
            var sentinel = Path.Combine(paths.DataRoot, "Data", "after-commit.txt");
            Directory.CreateDirectory(Path.GetDirectoryName(sentinel)!); File.WriteAllText(sentinel, "keep new default data");
            var continuation = reopen ? AppPaths.Open(paths.BootstrapRoot) : reset;
            Assert(continuation.DataRoot == paths.DataRoot && continuation.MissingDataRoot == custom.DataRoot);
            Reject<InvalidOperationException>(continuation.EnsureDataDirectories);
            using var resumed = new PluginManager(paths, compatibility);
            continuation.CompleteDataReset(resumed.DiscardDataRootState);
            continuation.EnsureDataDirectories();
            Assert(pointer.Load() is { DataRoot: null, DataReset: null });
            Assert(File.ReadAllText(sentinel) == "keep new default data" && File.ReadAllText(Path.Combine(custom.DataRoot, "keep.txt")) == "restored old data");
            Assert(resumed.Snapshot.Single(p => p.Id == current.Id) == (current with { Pending = null, Recovery = null, AwaitingLoad = false, Error = "" }));
            Assert(resumed.Snapshot.Single(p => p.Id == stale.Id) == (stale with { Pending = null, Recovery = null, AwaitingLoad = false, Error = "" }));
            Assert(resumed.Snapshot.Single(p => p.Id == other.Id) == other);
            Assert(AppPaths.Open(paths.BootstrapRoot) is { MissingDataRoot: null } opened && opened.DataRoot == paths.DataRoot);
        });
        check("Data reset markers reject conflicting pointers and another installation without rewriting evidence", () =>
        {
            var paths = Paths();
            var marker = new DataResetRequest(paths.DataRoot + "-missing", AppPaths.Absolute(AppContext.BaseDirectory));
            BootstrapSettings[] conflicts = [new() { DataReset = marker, DataRoot = marker.Source },
                new() { DataReset = marker, PreviousDataRoot = marker.Source },
                new() { DataReset = marker, Migration = new(Guid.NewGuid().ToString("N"), marker.Source, marker.Source + "-moved", marker.AppRoot) }];
            var pointer = new JsonFileStore<BootstrapSettings>(paths.BootstrapFile);
            foreach (var conflict in conflicts)
            {
                pointer.Save(conflict); var before = File.ReadAllBytes(paths.BootstrapFile);
                Reject<InvalidDataException>(() => AppPaths.Open(paths.BootstrapRoot));
                Assert(File.ReadAllBytes(paths.BootstrapFile).SequenceEqual(before));
            }
            pointer.Save(new() { DataReset = marker with { AppRoot = paths.AppRoot } });
            var owned = File.ReadAllBytes(paths.BootstrapFile);
            Reject<IOException>(() => AppPaths.Open(paths.BootstrapRoot));
            Assert(File.ReadAllBytes(paths.BootstrapFile).SequenceEqual(owned));
        });
        foreach (var failPointer in new[] { false, true })
        if (OperatingSystem.IsWindows()) check("Uninstall survives failed reset " + (failPointer ? "pointer save" : "cleanup") + " and restoration of the old root", () =>
        {
            var paths = Paths();
            var custom = new AppPaths(paths.AppRoot, paths.BootstrapRoot, paths.DataRoot + "-custom");
            custom.EnsureDataDirectories();
            ManagedPlugin queued;
            using (var manager = new PluginManager(custom, compatibility))
            {
                Install(manager, custom);
                Assert(manager.QueueChange("Checks.Management", PluginChangeKind.Uninstall, []) is null);
                queued = manager.Snapshot.Single();
            }
            var code = Path.Combine(paths.PluginRoot, queued.Id);
            var trash = Path.Combine(paths.PluginRoot, ".management", "removed", queued.Pending!.Token);
            Directory.CreateDirectory(Path.GetDirectoryName(trash)!); Directory.Move(code, trash);
            var savedRoot = custom.DataRoot + "-saved";
            Directory.Move(custom.DataRoot, savedRoot); // Missing now, restored after the failed reset.
            var pointer = new JsonFileStore<BootstrapSettings>(paths.BootstrapFile);
            pointer.Save(new() { DataRoot = custom.DataRoot });
            var stale = Path.Combine(paths.ConfigRoot, "locked.txt"); File.WriteAllText(stale, "stale default data");
            var reset = AppPaths.Open(paths.BootstrapRoot);
            using (var manager = new PluginManager(paths, compatibility))
            {
                using (var locked = new FileStream(failPointer ? paths.BootstrapFile : stale, FileMode.Open, FileAccess.Read, FileShare.Read))
                    Reject<IOException>(() => reset.CompleteDataReset(manager.DiscardDataRootState));
                Assert(pointer.Load().DataRoot == custom.DataRoot && manager.Snapshot.Single().Pending == queued.Pending);
            }
            Directory.Move(savedRoot, custom.DataRoot);
            var reopened = AppPaths.Open(paths.BootstrapRoot);
            Assert(reopened.MissingDataRoot is null && reopened.DataRoot == custom.DataRoot);
            using var resumed = new PluginManager(custom, compatibility);
            resumed.ApplyPending();
            Assert(resumed.Snapshot.Single() is { ActiveVersion: null, Pending: null, Error: "" });
            Assert(!Directory.Exists(code) && !Directory.Exists(trash));
        });
        foreach (var movedCode in new[] { false, true })
            check("Factory reset completes " + (movedCode ? "interrupted" : "queued") + " uninstall after losing its data root", () =>
        {
            var paths = Paths();
            var custom = new AppPaths(paths.AppRoot, paths.BootstrapRoot, paths.DataRoot + "-custom");
            custom.EnsureDataDirectories();
            ManagedPlugin queued;
            using (var manager = new PluginManager(custom, compatibility))
            {
                Install(manager, custom);
                Assert(manager.QueueChange("Checks.Management", PluginChangeKind.Uninstall, []) is null);
                queued = manager.Snapshot.Single();
            }
            var code = Path.Combine(paths.PluginRoot, queued.Id);
            var trash = Path.Combine(paths.PluginRoot, ".management", "removed", queued.Pending!.Token);
            if (movedCode)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(trash)!);
                Directory.Move(code, trash); // Simulate exit after moving code but before deleting it.
                queued = queued with { Error = "Interrupted uninstall" };
            }
            var unrelated = queued with { Id = "Checks.Other", Pending = queued.Pending with
                { Kind = PluginChangeKind.Disable, Token = Guid.NewGuid().ToString("N"), DataRoot = custom.DataRoot + "-other" } };
            var store = new JsonFileStore<PluginManagementState>(Path.Combine(paths.PluginRoot, ".management", "state.json"), PluginManagementState.Validate);
            store.Save(new() { Plugins = [queued, unrelated] });
            new JsonFileStore<BootstrapSettings>(paths.BootstrapFile).Save(new() { DataRoot = custom.DataRoot });
            Directory.Delete(custom.DataRoot, recursive: true); // Isolated fixture only.
            var reset = AppPaths.Open(paths.BootstrapRoot);
            using (var manager = new PluginManager(paths, compatibility))
            {
                reset.CompleteDataReset(manager.DiscardDataRootState);
                Assert(manager.Snapshot.Single(p => p.Id == queued.Id) == queued);
                Assert(manager.Snapshot.Single(p => p.Id == unrelated.Id) == unrelated);
            }
            // Reopen to prove the recovery request was persisted, not just changed in memory.
            using var reopened = new PluginManager(paths, compatibility);
            reopened.ApplyPending();
            Assert(reopened.Snapshot.Single(p => p.Id == queued.Id) is { ActiveVersion: null, Pending: null, Error: "" });
            Assert(!Directory.Exists(code) && !Directory.Exists(trash));
            Assert(store.Load().Plugins.Single(p => p.Id == queued.Id).ActiveVersion is null);
            Assert(reopened.Snapshot.Single(p => p.Id == unrelated.Id).Pending == unrelated.Pending);
        });
        foreach (var movedCode in new[] { false, true })
        if (OperatingSystem.IsWindows()) check("Missing data root transaction discard retries after state save failure, moved=" + movedCode, () =>
        {
            var paths = Paths(); using var manager = new PluginManager(paths, compatibility);
            Assert(manager.QueueInstall(Zip(paths), []) is null);
            var pending = manager.Snapshot.Single();
            var target = Path.Combine(paths.PluginRoot, pending.Id, pending.Pending!.Version!);
            if (movedCode)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                Directory.Move(Path.Combine(paths.PluginRoot, ".management", "staging", pending.Pending.Token, pending.Id, pending.Pending.Version!), target);
            }
            using (var locked = new FileStream(Path.Combine(paths.PluginRoot, ".management", "state.json"), FileMode.Open, FileAccess.Read, FileShare.None))
                Reject<IOException>(() => manager.DiscardDataRootState(paths.DataRoot));
            Assert(manager.Snapshot.Single().Pending == pending.Pending && !Directory.Exists(target));
            manager.DiscardDataRootState(paths.DataRoot);
            Assert(manager.Snapshot.Single().Pending is null);
            Assert(manager.QueueInstall(Zip(paths), []) is null);
        });
        CheckManifestReaders(Paths, check);
        check("Management rejects ZIP traversal and case duplicate names", () =>
        {
            var paths = Paths(); using var manager = new PluginManager(paths, compatibility);
            Reject<InvalidDataException>(() => manager.QueueInstall(Zip(paths, extra: a => a.CreateEntry("../escape.txt")), []));
            Reject<InvalidDataException>(() => manager.QueueInstall(Zip(paths, extra: a => a.CreateEntry("PLUGIN.JSON")), []));
            Assert(manager.Snapshot.Count == 0 && !File.Exists(Path.Combine(paths.PluginRoot, "escape.txt")));
        });
        check("Management rejects link and Windows ambiguous ZIP paths", () =>
        {
            var paths = Paths(); using var manager = new PluginManager(paths, compatibility);
            Reject<InvalidDataException>(() => manager.QueueInstall(Zip(paths, extra: a => a.CreateEntry("link").ExternalAttributes = unchecked((int)0xA0000000)), []));
            foreach (var name in new[] { "file:stream", "CON.txt", "trailing. ", "/absolute", "sub\\..\\x" })
                Reject<InvalidDataException>(() => manager.QueueInstall(Zip(paths, extra: a => a.CreateEntry(name)), []));
        });
        check("Management rejects missing DLL and incompatible SDK", () =>
        {
            var paths = Paths(); using var manager = new PluginManager(paths, compatibility);
            Reject<FileNotFoundException>(() => manager.QueueInstall(Zip(paths, includeDll: false), []));
            Reject<InvalidDataException>(() => manager.QueueInstall(Zip(paths, Manifest() with { ApiVersion = "2.0" }), []));
            Assert(manager.Snapshot.Count == 0);
        });
        check("Management never overwrites same version or changed ID casing", () =>
        {
            var paths = Paths(); using var manager = new PluginManager(paths, compatibility); Install(manager, paths);
            var original = File.ReadAllBytes(Path.Combine(paths.PluginRoot, "Checks.Management", "1.0.0", "Fixture.dll"));
            Assert(manager.QueueInstall(Zip(paths), [])?.Contains("此版本已存在") == true);
            Reject<InvalidDataException>(() => manager.QueueInstall(Zip(paths, Manifest("2.0.0", "checks.management")), []));
            Assert(original.SequenceEqual(File.ReadAllBytes(Path.Combine(paths.PluginRoot, "Checks.Management", "1.0.0", "Fixture.dll"))));
        });
        check("Management activation detects tampered staged package", () =>
        {
            var paths = Paths(); using var manager = new PluginManager(paths, compatibility);
            Assert(manager.QueueInstall(Zip(paths), []) is null); var entry = manager.Snapshot.Single();
            File.WriteAllText(Path.Combine(paths.PluginRoot, ".management", "staging", entry.Pending!.Token, entry.Id, "1.0.0", "extra.txt"), "tampered");
            manager.ApplyPending();
            Assert(manager.Snapshot.Single().ActiveVersion is null && manager.Snapshot.Single().Error.Length != 0);
            manager.CancelPending(entry.Id);
            Assert(manager.Snapshot.Single().Pending is null && manager.Snapshot.Single().Error.Length == 0);
            Assert(manager.QueueInstall(Zip(paths), []) is null); // Bad install can be replaced through the supported flow.
        });
        check("Management first adoption preserves original manifest ID casing", () =>
        {
            var paths = Paths();
            var directory = Path.Combine(paths.PluginRoot, "Checks.Management", "1.0.0"); Directory.CreateDirectory(directory);
            File.WriteAllText(Path.Combine(directory, "plugin.json"), JsonSerializer.Serialize(Manifest(), JsonOptions.Value));
            File.Copy(typeof(IPlugin).Assembly.Location, Path.Combine(directory, "Fixture.dll"));
            using var manager = new PluginManager(paths, compatibility);
            var host = new PluginHost(paths, compatibility, new AppLog(paths.LogRoot)); host.Discover([]);
            Reject<InvalidDataException>(() => manager.QueueInstall(Zip(paths, Manifest("2.0.0", "checks.management")), host.Records));
            Assert(manager.Snapshot.Count == 0);
        });
        check("Management selects one version and overrides legacy disabled list", () =>
        {
            var paths = Paths(); using var manager = new PluginManager(paths, compatibility); Install(manager, paths);
            Assert(manager.QueueInstall(Zip(paths, Manifest("2.0.0")), []) is null); manager.ApplyPending();
            var host = new PluginHost(paths, compatibility, new AppLog(paths.LogRoot));
            host.Discover(["Checks.Management"], manager.Snapshot);
            Assert(host.Records.Count == 1 && host.Records[0].Manifest?.Version == "2.0.0" && host.Records[0].State == PluginState.Discovered);
            Assert(manager.QueueChange("Checks.Management", PluginChangeKind.Disable, host.Records) is null); manager.ApplyPending();
            host.Discover([], manager.Snapshot); Assert(host.Records.Single().State == PluginState.Disabled);
        });
        check("Management update snapshots last data and rollback retains failed data", () =>
        {
            var paths = Paths(); using var manager = new PluginManager(paths, compatibility); Install(manager, paths);
            var data = paths.GetPluginDataDirectory("Checks.Management"); Directory.CreateDirectory(data);
            var relative = Path.Combine("profiles", "default", "preferences.json");
            var config = Path.Combine(data, relative);
            var empty = Path.Combine(data, "profiles", "default", "empty");
            Directory.CreateDirectory(empty);
            File.WriteAllText(config, "before request");
            Assert(manager.QueueInstall(Zip(paths, Manifest("2.0.0")), []) is null);
            File.WriteAllText(config, "last old-version save");
            manager.ApplyPending(); File.WriteAllText(config, "new-version format");
            Directory.Delete(empty);
            var recovery = manager.Snapshot.Single().Recovery!;
            manager.RecordLoadResults([new PluginRecord("fixture", Manifest("2.0.0"), PluginState.Failed, "Injected outcome")]);
            Assert(manager.Snapshot.Single().Error.Length != 0);
            Assert(manager.QueueChange("Checks.Management", PluginChangeKind.Rollback, []) is null); manager.ApplyPending();
            Assert(manager.Snapshot.Single() is { ActiveVersion: "1.0.0", Enabled: true, AwaitingLoad: true });
            Assert(File.ReadAllText(config) == "last old-version save" && Directory.Exists(empty));
            Assert(File.ReadAllText(Path.Combine(paths.DataRoot, "Data", ".plugin-backups", recovery.Token, "before-rollback", relative)) == "new-version format");
        });
        check("Management rollback keeps a disabled plugin disabled after an update", () =>
        {
            var paths = Paths(); using var manager = new PluginManager(paths, compatibility); Install(manager, paths);
            Assert(manager.QueueChange("Checks.Management", PluginChangeKind.Disable, []) is null); manager.ApplyPending();
            Assert(manager.QueueInstall(Zip(paths, Manifest("2.0.0")), []) is null); manager.ApplyPending();
            Assert(manager.Snapshot.Single() is { ActiveVersion: "2.0.0", Enabled: false, Recovery.HadData: false });
            Assert(manager.QueueChange("Checks.Management", PluginChangeKind.Rollback, []) is null); manager.ApplyPending();
            Assert(manager.Snapshot.Single() is { ActiveVersion: "1.0.0", Enabled: false, AwaitingLoad: false, Pending: null });
            var host = new PluginHost(paths, compatibility, new AppLog(paths.LogRoot));
            host.Discover([], manager.Snapshot); Assert(host.Records.Single().State == PluginState.Disabled);
        });
        check("Management update retains its request until the plugin data directory can be backed up", () =>
        {
            var paths = Paths(); using var manager = new PluginManager(paths, compatibility); Install(manager, paths);
            Assert(manager.QueueInstall(Zip(paths, Manifest("2.0.0")), []) is null);
            var queued = manager.Snapshot.Single();
            var data = paths.GetPluginDataDirectory(queued.Id);
            Directory.CreateDirectory(Path.GetDirectoryName(data)!);
            File.WriteAllText(data, "occupied");
            var snapshot = Path.Combine(paths.DataRoot, "Data", ".plugin-backups", queued.Pending!.Token);
            void RequirePending()
            {
                var item = manager.Snapshot.Single();
                Assert(item.Pending == queued.Pending && item.ActiveVersion == queued.ActiveVersion && item.Error.Length != 0);
                Assert(!File.Exists(Path.Combine(snapshot, "snapshot.json")));
            }
            manager.ApplyPending(); RequirePending();
            Assert(File.ReadAllText(data) == "occupied");
            File.Delete(data); Directory.CreateDirectory(data);
            var config = Path.Combine(data, "preferences.json");
            File.WriteAllText(config, "old data");
            using (var locked = new FileStream(config, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            {
                manager.ApplyPending(); RequirePending();
            }
            manager.ApplyPending();
            Assert(manager.Snapshot.Single() is { ActiveVersion: "2.0.0", Pending: null, Recovery.HadData: true, Error: "" });
            Assert(File.ReadAllText(Path.Combine(snapshot, "saved", "preferences.json")) == "old data");
        });
        check("Management pending changes block migration before copying", () =>
        {
            var paths = Paths(); using var manager = new PluginManager(paths, compatibility);
            Install(manager, paths);
            var migration = new DataRootMigration(paths);
            var target = paths.DataRoot + "-moved";
            Assert(manager.QueueChange("Checks.Management", PluginChangeKind.Disable, []) is null);
            Assert(migration.Queue(target, manager) is not null && !Directory.Exists(target));
            manager.CancelPending("Checks.Management");
            Assert(migration.Queue(target, manager) is null);
            Assert(manager.QueueChange("Checks.Management", PluginChangeKind.Disable, []) is null);
            Assert(migration.ApplyAtStartup(manager, null, default).Error is not null);
            Assert(!Directory.Exists(target) && migration.Snapshot.DataRoot is null && manager.Snapshot.Single().Pending is not null);
        });
        check("Repeated migration validates rebound snapshot backups before resumed cleanup", () =>
        {
            var paths = Paths(); using var manager = new PluginManager(paths, compatibility); Install(manager, paths);
            Assert(manager.QueueInstall(Zip(paths, Manifest("2.0.0")), []) is null); manager.ApplyPending();
            manager.RecordLoadResults([new PluginRecord("fixture", Manifest("2.0.0"), PluginState.Loaded, "State fixture")]);
            var recovery = manager.Snapshot.Single().Recovery!;
            var first = new DataRootMigration(paths);
            Assert(first.Queue(paths.DataRoot + "-first", manager) is null);
            var moved = first.ApplyAtStartup(manager, null, default);
            moved.TargetLease?.Dispose();
            var second = new DataRootMigration(moved.Paths);
            var destination = moved.Paths.DataRoot + "-longer-second-destination";
            Assert(second.Queue(destination, manager) is null);
            using var cancel = new CancellationTokenSource();
            Reject<OperationCanceledException>(() => second.ApplyAtStartup(manager,
                new CallbackProgress(message => { if (message == "正在清理旧应用数据…") cancel.Cancel(); }), cancel.Token));
            var sourceMetadata = Path.Combine(moved.Paths.DataRoot, "Data", ".plugin-backups", recovery.Token, "snapshot.json");
            var targetMetadata = Path.Combine(destination, "Data", ".plugin-backups", recovery.Token, "snapshot.json");
            Assert(new JsonFileStore<PluginManager.RecoveryMetadata>(sourceMetadata + ".bak").Load().DataRoot == paths.DataRoot);
            Assert(new JsonFileStore<PluginManager.RecoveryMetadata>(targetMetadata + ".bak").Load().DataRoot == moved.Paths.DataRoot);
            var backup = File.ReadAllText(targetMetadata + ".bak");
            var damaged = JsonSerializer.Deserialize<PluginManager.RecoveryMetadata>(backup, JsonOptions.Value)! with { Digest = "damaged" };
            File.WriteAllText(targetMetadata + ".bak", JsonSerializer.Serialize(damaged, JsonOptions.Value));
            var resumed = new DataRootMigration(new AppPaths(paths.AppRoot, paths.BootstrapRoot, destination));
            Reject<IOException>(() => resumed.ApplyAtStartup(manager, null, default));
            Assert(File.Exists(sourceMetadata) && File.Exists(sourceMetadata + ".bak") && resumed.Snapshot.Migration is not null);
            File.WriteAllText(targetMetadata + ".bak", backup);
            Assert(resumed.ApplyAtStartup(manager, null, default).Error is null && resumed.Snapshot.Migration is null);
            Assert(!Directory.Exists(Path.Combine(moved.Paths.DataRoot, "Data")));
        });
        check("Management rollback uses migrated snapshots after original business data is cleaned", () =>
        {
            var paths = Paths(); using var manager = new PluginManager(paths, compatibility); Install(manager, paths);
            var data = paths.GetPluginDataDirectory("Checks.Management"); Directory.CreateDirectory(data);
            File.WriteAllText(Path.Combine(data, "preferences.json"), "old format");
            File.WriteAllText(Path.Combine(data, "empty.txt"), "");
            Directory.CreateDirectory(Path.Combine(data, "nested"));
            File.WriteAllBytes(Path.Combine(data, "nested", "data.bin"), Enumerable.Repeat((byte)0xA5, 70000).ToArray());
            Assert(manager.QueueInstall(Zip(paths, Manifest("2.0.0")), []) is null); manager.ApplyPending();
            File.WriteAllText(Path.Combine(data, "preferences.json"), "new format");
            manager.RecordLoadResults([new PluginRecord("fixture", Manifest("2.0.0"), PluginState.Loaded, "State fixture")]);
            var recovery = manager.Snapshot.Single().Recovery!;
            // Frozen legacy digest: ordered relative UTF-8 paths + NUL + each file's SHA256.
            // Empty/nested files and data spanning the hash buffer must remain compatible.
            var originalSnapshot = Path.Combine(paths.DataRoot, "Data", ".plugin-backups", recovery.Token, "snapshot.json");
            Assert(new JsonFileStore<PluginManager.RecoveryMetadata>(originalSnapshot).Load().Digest ==
                "E191F92B422840CD6A634D4174346F49274A3ABD2768D5A8868C2A782A25A678");
            var migration = new DataRootMigration(paths);
            Assert(migration.Queue(paths.DataRoot + "-moved", manager) is null);
            var result = migration.ApplyAtStartup(manager, null, default); using var lease = result.TargetLease;
            Assert(result.Error is null && manager.Snapshot.Single().Recovery!.DataRoot == result.Paths.DataRoot);
            Assert(!File.Exists(originalSnapshot));
            Assert(manager.QueueChange("Checks.Management", PluginChangeKind.Rollback, []) is null);
            Assert(manager.Snapshot.Single().Pending!.DataRoot == result.Paths.DataRoot);
            manager.ApplyPending();
            Assert(manager.Snapshot.Single() is { ActiveVersion: "1.0.0", Pending: null });
            Assert(File.ReadAllText(Path.Combine(result.Paths.GetPluginDataDirectory("Checks.Management"), "preferences.json")) == "old format");
            Assert(!Directory.Exists(data));
        });
        foreach (var interrupt in new[] { false, true })
            check("Migration retires only stale target-profile recovery records" + (interrupt ? " after restart" : ""), () =>
        {
            var paths = Paths(); using var manager = new PluginManager(paths, compatibility); Install(manager, paths);
            Assert(manager.QueueInstall(Zip(paths, Manifest("2.0.0")), []) is null); manager.ApplyPending();
            manager.RecordLoadResults([new PluginRecord("fixture", Manifest("2.0.0"), PluginState.Loaded, "State fixture")]);
            var target = paths.DataRoot + "-moved";
            var stale = new ManagedPlugin { Id = "Checks.OldProfile", ActiveVersion = "2.0.0", Enabled = false,
                Recovery = new("1.0.0", Guid.NewGuid().ToString("N"), target, true) };
            var other = stale with { Id = "Checks.OtherProfile", Recovery = stale.Recovery! with { DataRoot = target + "-other" } };
            var store = new JsonFileStore<PluginManagementState>(Path.Combine(paths.PluginRoot, ".management", "state.json"), PluginManagementState.Validate);
            manager.Dispose();
            var state = store.Load();
            store.Save(state with { Plugins = [.. state.Plugins, stale, other] });
            using var prepared = new PluginManager(paths, compatibility);
            var migration = new DataRootMigration(paths);
            Assert(migration.Queue(target, prepared) is null);
            if (interrupt)
            {
                using var cancel = new CancellationTokenSource();
                Reject<OperationCanceledException>(() => migration.ApplyAtStartup(prepared,
                    new CallbackProgress(message => { if (message == "正在完成插件回退记录…") cancel.Cancel(); }), cancel.Token));
                Assert(migration.Snapshot.DataRoot == target && prepared.Snapshot.Single(p => p.Id == stale.Id) == stale);
                prepared.Dispose();
                var next = new AppPaths(paths.AppRoot, paths.BootstrapRoot, target);
                using var targetLease = new InstanceLease(target);
                using var resumed = new PluginManager(next, compatibility);
                Assert(new DataRootMigration(next).ApplyAtStartup(resumed, null, default).Error is null);
            }
            else
            {
                var result = migration.ApplyAtStartup(prepared, null, default); using var lease = result.TargetLease;
                Assert(result.Error is null);
            }
            var final = store.Load().Plugins;
            Assert(final.Single(p => p.Id == stale.Id) == (stale with { Recovery = null }));
            Assert(final.Single(p => p.Id == other.Id) == other);
            Assert(final.Single(p => p.Id == "Checks.Management").Recovery!.DataRoot == target);
            Assert(migration.Snapshot.Migration is null);
        });
        check("A copied recovery snapshot lost after rebinding still blocks cleanup on restart", () =>
        {
            var paths = Paths(); using var manager = new PluginManager(paths, compatibility); Install(manager, paths);
            Assert(manager.QueueInstall(Zip(paths, Manifest("2.0.0")), []) is null); manager.ApplyPending();
            manager.RecordLoadResults([new PluginRecord("fixture", Manifest("2.0.0"), PluginState.Loaded, "State fixture")]);
            var recovery = manager.Snapshot.Single().Recovery!;
            var relative = Path.Combine("Data", ".plugin-backups", recovery.Token, "snapshot.json");
            var migration = new DataRootMigration(paths); var target = paths.DataRoot + "-moved";
            Assert(migration.Queue(target, manager) is null);
            using var cancel = new CancellationTokenSource();
            Reject<OperationCanceledException>(() => migration.ApplyAtStartup(manager,
                new CallbackProgress(message => { if (message == "正在清理旧应用数据…") cancel.Cancel(); }), cancel.Token));
            Assert(manager.Snapshot.Single().Recovery!.DataRoot == target);
            manager.Dispose();
            File.Delete(Path.Combine(target, relative));
            var next = new AppPaths(paths.AppRoot, paths.BootstrapRoot, target);
            using var targetLease = new InstanceLease(target);
            using var resumed = new PluginManager(next, compatibility);
            Reject<IOException>(() => new DataRootMigration(next).ApplyAtStartup(resumed, null, default));
            Assert(resumed.Snapshot.Single().Recovery!.Token == recovery.Token);
            Assert(File.Exists(Path.Combine(paths.DataRoot, relative)) && migration.Snapshot.Migration is not null);
        });
        foreach (var afterCommit in new[] { false, true })
            check("Migration snapshot cancellation resumes " + (afterCommit ? "after" : "before") + " pointer commit", () =>
        {
            var paths = Paths(); using var manager = new PluginManager(paths, compatibility); Install(manager, paths);
            var data = paths.GetPluginDataDirectory("Checks.Management"); Directory.CreateDirectory(data);
            File.WriteAllText(Path.Combine(data, "fixture.txt"), "retained source");
            Assert(manager.QueueInstall(Zip(paths, Manifest("2.0.0")), []) is null); manager.ApplyPending();
            manager.RecordLoadResults([new PluginRecord("fixture", Manifest("2.0.0"), PluginState.Loaded, "State fixture")]);
            var migration = new DataRootMigration(paths); var target = paths.DataRoot + "-moved";
            Assert(migration.Queue(target, manager) is null);
            using var cancel = new CancellationTokenSource();
            var phase = afterCommit ? "正在完成插件回退记录…" : "正在校验插件回退快照…";
            Reject<OperationCanceledException>(() => migration.ApplyAtStartup(manager,
                new CallbackProgress(message => { if (message == phase) cancel.Cancel(); }), cancel.Token));
            Assert(migration.Snapshot.DataRoot == (afterCommit ? target : null));
            Assert(migration.Snapshot.Migration is { Error: null });
            Assert(manager.Snapshot.Single().Recovery!.DataRoot == paths.DataRoot);
            manager.Dispose(); // Reopen as the next startup would, using the persisted pointer.
            var next = afterCommit ? new AppPaths(paths.AppRoot, paths.BootstrapRoot, target) : paths;
            using var sourceLease = new InstanceLease(next.DataRoot);
            using var resumedManager = new PluginManager(next, compatibility);
            var scratch = Path.Combine(target, ".tractortool-migration-copy.tmp");
            // All final files already exist; retry must still reclaim abandoned scratch space.
            if (!afterCommit) File.WriteAllText(scratch, "incomplete scratch");
            var resumed = new DataRootMigration(next).ApplyAtStartup(resumedManager, null, default);
            using var targetLease = resumed.TargetLease;
            Assert(resumed.Error is null && migration.Snapshot.Migration is null);
            Assert(resumedManager.Snapshot.Single().Recovery!.DataRoot == target);
            Assert(!File.Exists(scratch));
            Assert(!Directory.Exists(data));
        });
        check("Migration detects damaged recovery snapshots before committing the pointer", () =>
        {
            var paths = Paths(); using var manager = new PluginManager(paths, compatibility); Install(manager, paths);
            Assert(manager.QueueInstall(Zip(paths, Manifest("2.0.0")), []) is null); manager.ApplyPending();
            manager.RecordLoadResults([new PluginRecord("fixture", Manifest("2.0.0"), PluginState.Loaded, "State fixture")]);
            var recovery = manager.Snapshot.Single().Recovery!;
            var backup = Path.Combine(paths.DataRoot, "Data", ".plugin-backups", recovery.Token, "saved", "unexpected.txt");
            File.WriteAllText(backup, "damaged snapshot fixture");
            var migration = new DataRootMigration(paths);
            Assert(migration.Queue(paths.DataRoot + "-moved", manager) is null);
            var result = migration.ApplyAtStartup(manager, null, default);
            Assert(result.Error?.Contains("回退快照无效") == true && migration.Snapshot.DataRoot is null);
            Assert(manager.Snapshot.Single().Recovery!.DataRoot == paths.DataRoot && File.ReadAllText(backup) == "damaged snapshot fixture");
        });
        if (OperatingSystem.IsWindows()) check("Migration resumes after pointer commit and a locked plugin management state", () =>
        {
            var paths = Paths(); using var manager = new PluginManager(paths, compatibility); Install(manager, paths);
            var data = paths.GetPluginDataDirectory("Checks.Management"); Directory.CreateDirectory(data);
            File.WriteAllText(Path.Combine(data, "fixture.txt"), "retained source");
            Assert(manager.QueueInstall(Zip(paths, Manifest("2.0.0")), []) is null); manager.ApplyPending();
            manager.RecordLoadResults([new PluginRecord("fixture", Manifest("2.0.0"), PluginState.Loaded, "State fixture")]);
            var migration = new DataRootMigration(paths);
            var target = paths.DataRoot + "-moved";
            Assert(migration.Queue(target, manager) is null);
            using (var busy = new FileStream(Path.Combine(paths.PluginRoot, ".management", "state.json"), FileMode.Open, FileAccess.Read, FileShare.Read))
                Reject<IOException>(() => migration.ApplyAtStartup(manager, null, default));
            Assert(migration.Snapshot.DataRoot == target && migration.Snapshot.Migration is not null);
            Assert(manager.Snapshot.Single().Recovery!.DataRoot == paths.DataRoot);
            using var targetLease = new InstanceLease(target);
            var next = new AppPaths(paths.AppRoot, paths.BootstrapRoot, target);
            var resumed = new DataRootMigration(next).ApplyAtStartup(manager, null, default);
            Assert(resumed.Error is null && migration.Snapshot.Migration is null);
            Assert(manager.Snapshot.Single().Recovery!.DataRoot == target);
            Assert(!Directory.Exists(data));
        });
        check("Management pending change rejects different data profile", () =>
        {
            var paths = Paths();
            using (var manager = new PluginManager(paths, compatibility)) Assert(manager.QueueInstall(Zip(paths), []) is null);
            var other = new AppPaths(paths.AppRoot, paths.DataRoot + "-other"); other.EnsureDataDirectories();
            using var next = new PluginManager(other, compatibility); next.ApplyPending();
            Assert(next.Snapshot.Single().Pending is not null && next.Snapshot.Single().ActiveVersion is null && next.Snapshot.Single().Error.Length != 0);
        });
        check("Management resumes activation after directory move before state save", () =>
        {
            var paths = Paths();
            using (var manager = new PluginManager(paths, compatibility))
            {
                Assert(manager.QueueInstall(Zip(paths), []) is null); var item = manager.Snapshot.Single();
                var target = Path.Combine(paths.PluginRoot, item.Id, "1.0.0"); Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                Directory.Move(Path.Combine(paths.PluginRoot, ".management", "staging", item.Pending!.Token, item.Id, "1.0.0"), target);
            }
            using var reopened = new PluginManager(paths, compatibility); reopened.ApplyPending();
            Assert(reopened.Snapshot.Single().ActiveVersion == "1.0.0" && reopened.Snapshot.Single().Pending is null);
        });
        check("Management uninstall removes code and preserves user data", () =>
        {
            var paths = Paths(); using var manager = new PluginManager(paths, compatibility); Install(manager, paths);
            var data = paths.GetPluginDataDirectory("Checks.Management"); Directory.CreateDirectory(data);
            File.WriteAllText(Path.Combine(data, "keep.txt"), "user fixture");
            Assert(manager.QueueChange("Checks.Management", PluginChangeKind.Uninstall, []) is null);
            Assert(Directory.Exists(Path.Combine(paths.PluginRoot, "Checks.Management")));
            manager.ApplyPending();
            Assert(manager.Snapshot.Single().ActiveVersion is null && !Directory.Exists(Path.Combine(paths.PluginRoot, "Checks.Management")));
            Assert(File.ReadAllText(Path.Combine(data, "keep.txt")) == "user fixture");
        });
        foreach (var occupied in new[] { "source", "trash", "trash parent" })
            check("Management uninstall retains its request when " + occupied + " is occupied by a file", () =>
        {
            var paths = Paths();
            ManagedPlugin queued;
            string source, trash, blocked, saved;
            using (var manager = new PluginManager(paths, compatibility))
            {
                Install(manager, paths);
                var data = paths.GetPluginDataDirectory("Checks.Management"); Directory.CreateDirectory(data);
                File.WriteAllText(Path.Combine(data, "keep.txt"), "user fixture");
                Assert(manager.QueueChange("Checks.Management", PluginChangeKind.Uninstall, []) is null);
                queued = manager.Snapshot.Single();
                source = Path.Combine(paths.PluginRoot, queued.Id);
                trash = Path.Combine(paths.PluginRoot, ".management", "removed", queued.Pending!.Token);
                blocked = occupied switch { "source" => source, "trash" => trash, _ => Path.GetDirectoryName(trash)! };
                saved = Path.Combine(paths.PluginRoot, ".management", "saved-" + queued.Pending.Token);
                Directory.Move(source, saved);
                Directory.CreateDirectory(Path.GetDirectoryName(blocked)!);
                File.WriteAllText(blocked, "conflicting file");
                manager.ApplyPending();
                var failed = manager.Snapshot.Single();
                Assert(failed.ActiveVersion == queued.ActiveVersion && failed.Pending == queued.Pending && failed.Error.Length != 0);
                Assert(File.ReadAllText(blocked) == "conflicting file" && File.Exists(Path.Combine(saved, "1.0.0", "Fixture.dll")));
                Assert(new JsonFileStore<PluginManagementState>(Path.Combine(paths.PluginRoot, ".management", "state.json")).Load().Plugins.Single() == failed);
            }
            File.Delete(blocked);
            var restored = occupied == "source" ? source : trash;
            Directory.CreateDirectory(Path.GetDirectoryName(restored)!);
            Directory.Move(saved, restored);
            using var resumed = new PluginManager(paths, compatibility);
            resumed.ApplyPending();
            Assert(resumed.Snapshot.Single() is { ActiveVersion: null, Pending: null, Error: "" });
            Assert(!Directory.Exists(source) && !Directory.Exists(trash));
            Assert(File.ReadAllText(Path.Combine(paths.GetPluginDataDirectory(queued.Id), "keep.txt")) == "user fixture");
        });
        check("Management rejects a state directory and retains disabled selection after repair", () =>
        {
            var paths = Paths();
            ManagedPlugin disabled;
            using (var manager = new PluginManager(paths, compatibility))
            {
                Install(manager, paths);
                Assert(manager.QueueChange("Checks.Management", PluginChangeKind.Disable, []) is null);
                manager.ApplyPending();
                disabled = manager.Snapshot.Single();
                Assert(!disabled.Enabled && disabled.Pending is null);
            }
            var state = Path.Combine(paths.PluginRoot, ".management", "state.json");
            var saved = state + "-saved";
            File.Move(state, saved);
            Directory.CreateDirectory(state);
            try
            {
                Reject<InvalidDataException>(() => { using var rejected = new PluginManager(paths, compatibility); });
                Assert(Directory.Exists(state) && File.Exists(saved));
            }
            finally
            {
                Directory.Delete(state);
                File.Move(saved, state);
            }
            using var reopened = new PluginManager(paths, compatibility);
            Assert(reopened.Snapshot.Single() == disabled);
            var host = new PluginHost(paths, compatibility, new AppLog(paths.LogRoot));
            host.Discover([], reopened.Snapshot);
            Assert(host.Records.Single().State == PluginState.Disabled);
        });
        check("Management state write failure does not queue or redirect", () =>
        {
            var paths = Paths(); using var manager = new PluginManager(paths, compatibility); Install(manager, paths);
            using var locked = new FileStream(Path.Combine(paths.PluginRoot, ".management", "state.json"), FileMode.Open, FileAccess.Read, FileShare.None);
            Reject<IOException>(() => manager.QueueChange("Checks.Management", PluginChangeKind.Disable, []));
            Assert(manager.Snapshot.Single().Pending is null && !Directory.Exists(Path.Combine(paths.DataRoot, "Plugins")));
        });
    }
    private static void CheckManifestReaders(Func<AppPaths> newPaths, Action<string, Action> check)
    {
        var json = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "IndependentPlugin", "plugin.json"));
        var fixture = JsonSerializer.Deserialize<PluginManifest>(json, JsonOptions.Value)!;
        var compatibility = new HostCompatibility("windows", "win-x64", fixture.UiApiVersion, fixture.AvaloniaVersion);
        void Verify(string scenario, byte[] bytes, Action<Action>? reject = null) =>
            check("Directory and ZIP manifest readers agree on " + scenario, () =>
            {
                var paths = newPaths();
                var directory = Directory.CreateDirectory(Path.Combine(paths.DataRoot, fixture.Id, fixture.Version)).FullName;
                File.WriteAllBytes(Path.Combine(directory, "plugin.json"), bytes);
                File.Copy(typeof(IPlugin).Assembly.Location, Path.Combine(directory, fixture.EntryAssembly));
                var zip = Path.Combine(paths.DataRoot, "fixture.zip");
                ZipFile.CreateFromDirectory(directory, zip);
                using var manager = new PluginManager(paths, compatibility);
                if (reject is not null)
                {
                    reject(() => ManifestValidator.Read(directory));
                    reject(() => manager.QueueInstall(zip, []));
                    Assert(manager.Snapshot.Count == 0);
                    return;
                }
                Assert(ManifestValidator.Read(directory).Name == fixture.Name);
                Assert(manager.QueueInstall(zip, []) is null && manager.Snapshot.Single().Name == fixture.Name);
            });

        var utf8 = Encoding.UTF8.GetBytes(json);
        Verify("UTF-8", utf8);
        Verify("UTF-8 with BOM", [.. Encoding.UTF8.GetPreamble(), .. utf8]);
        Verify("UTF-16 with BOM", [.. Encoding.Unicode.GetPreamble(), .. Encoding.Unicode.GetBytes(json)]);
        var limit = Encoding.UTF8.GetBytes(json.PadRight(json.Length + 128 * 1024 - utf8.Length));
        Verify("exactly 128 KiB", limit);
        Verify("128 KiB plus one byte", [.. limit, (byte)' '], Reject<InvalidDataException>);
        var invalid = utf8.ToArray();
        invalid[Array.FindIndex(invalid, b => b >= 128)] = 0xff;
        Verify("invalid UTF-8 in text", invalid, Reject<JsonException>);
        foreach (var key in new[] { "id", "ID" })
            Verify("duplicate " + key, Encoding.UTF8.GetBytes(json.Insert(1, $"\"{key}\":\"Other\",")), Reject<JsonException>);
        Verify("reserved ID", Encoding.UTF8.GetBytes(json.Replace(fixture.Id, "CON")), Reject<InvalidDataException>);
        Verify("invalid version", Encoding.UTF8.GetBytes(json.Replace(fixture.Version, "01.0.0")), Reject<InvalidDataException>);
    }

    private static void Assert(bool condition) { if (!condition) throw new Exception("Management assertion failed"); }
    private sealed class NoProcesses : IProcessRunner
    {
        public Task<ProcessResult> RunAsync(ProcessRequest request, CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("History cleanup must not start a process.");
    }
    private static void Subscribe(PluginManager manager, string name, Action callback) =>
        typeof(PluginManager).GetEvent(name, BindingFlags.Instance | BindingFlags.NonPublic)!.GetAddMethod(true)!.Invoke(manager, [callback]);
    private sealed class CallbackProgress(Action<string> report) : IProgress<string>
    { public void Report(string value) => report(value); }
    private static void Reject<T>(Action action) where T : Exception
    {
        try { action(); } catch (T) { return; }
        throw new Exception("Expected " + typeof(T).Name);
    }
}

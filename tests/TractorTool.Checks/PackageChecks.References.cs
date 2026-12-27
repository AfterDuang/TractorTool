using System.Security.Cryptography;
using System.Text.Json;
using System.Net;
using System.Text.Json.Nodes;
using TractorTool.Contracts.Packages;
using TractorTool.Core.Packages;
using TractorTool.Core.Plugins;
using TractorTool.Core.Storage;

internal static partial class PackageChecks
{
    private static void RegisterReferenceChecks(Action<string, Func<string, Task>> test)
    {
        test("startup defers references until discovery and rechecks retained environment inputs on refresh", async path =>
        {
            var paths = new AppPaths(Path.Combine(path, "app"), Path.Combine(path, "data"));
            var active = WriteManifest(paths.PluginRoot, "2.0.0");
            var node = NodeEnvironmentChecks.WriteFixture(paths.DataRoot, active.Id).Environment.Definition;
            var saved = WriteManifest(paths.PluginRoot, node.PluginVersion, new PluginDependency("Recovery", "1.0.0"));
            var directory = Path.Combine(paths.PluginRoot, saved.Id, saved.Version);
            string Input(string name, string text)
            {
                var file = Path.Combine(directory, name);
                File.WriteAllText(file, text);
                return Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(file)));
            }
            saved = saved with
            {
                ApiVersion = "1.10",
                NodeEnvironments = [new() { Id = node.Id, NodeVersion = node.NodeVersion,
                    Project = "package.json", ProjectSha256 = Input("package.json", node.ProjectText),
                    Lock = "pnpm-lock.yaml", LockSha256 = Input("pnpm-lock.yaml", node.LockText) }]
            };
            File.WriteAllText(Path.Combine(directory, "plugin.json"), JsonSerializer.Serialize(saved));
            new JsonFileStore<PluginManagementState>(Path.Combine(paths.PluginRoot, ".management", "state.json")).Save(new()
            {
                Plugins = [new() { Id = active.Id, ActiveVersion = active.Version,
                    Recovery = new(saved.Version, Guid.NewGuid().ToString("N"), paths.DataRoot, false),
                    Pending = new(PluginChangeKind.Disable, Guid.NewGuid().ToString("N"), paths.DataRoot) }]
            });
            using var manager = new PluginManager(paths, new("windows", "win-x64", "1.2", "12.1.2"));
            using var http = Client(Archive());
            await using var service = Create(paths.PackageRoot, http, new Probe());
            using var references = new PluginPackageReferences(paths, manager, service);
            manager.ApplyPending();
            Require(service.ReferenceError.Length != 0 && service.GetPackages().All(p => p.Package.Id != "Recovery"));
            Require(!service.Node.GetEnvironments().Single().CanRemove);

            var record = new PluginRecord(Path.Combine(paths.PluginRoot, active.Id, active.Version), active, PluginState.Disabled, "");
            references.SetDiscovered([record], null);
            Require(service.ReferenceError == "" && service.GetPackages().Any(p => p.Package.Id == "Recovery"));
            Require(service.Node.GetEnvironments().Single().RequiredBy.Count == 1);
            var missingInput = active with { ApiVersion = saved.ApiVersion, NodeEnvironments = saved.NodeEnvironments };
            references.SetDiscovered([new(record.Directory, missingInput, PluginState.Disabled, "")], null);
            Require(service.ReferenceError.Length != 0 && service.GetPackages().Any(p => p.Package.Id == "Recovery"));
            File.AppendAllText(Path.Combine(directory, "pnpm-lock.yaml"), "changed");
            references.SetDiscovered([record], null);
            Require(service.ReferenceError.Contains("SHA256") && !service.Node.GetEnvironments().Single().CanRemove);
        });

        test("reference reconstruction includes disabled, pending and recovery manifests", async path =>
        {
            var paths = new AppPaths(Path.Combine(path, "app"), Path.Combine(path, "data"));
            var compatibility = new HostCompatibility("windows", "win-x64", "1.2", "12.1.2");
            var token = Guid.NewGuid().ToString("N");
            var active = WriteManifest(paths.PluginRoot, "2.0.0", new PluginDependency("Active", "1.0.0"));
            WriteManifest(paths.PluginRoot, "1.0.0", new PluginDependency("Recovery", "1.0.0"));
            WriteManifest(Path.Combine(paths.PluginRoot, ".management", "staging", token), "3.0.0", new PluginDependency("Pending", "1.0.0"));
            new JsonFileStore<PluginManagementState>(Path.Combine(paths.PluginRoot, ".management", "state.json")).Save(new()
            {
                Plugins = [new() { Id = "Test.Plugin", Name = "Plugin", ActiveVersion = "2.0.0", Enabled = false,
                    Recovery = new("1.0.0", Guid.NewGuid().ToString("N"), paths.DataRoot, false),
                    Pending = new(PluginChangeKind.Activate, token, paths.DataRoot, "3.0.0", new string('0', 64)) }]
            });
            using var manager = new PluginManager(paths, compatibility);
            using var http = Client(Archive()); await using var service = Create(paths.PackageRoot, http, new Probe());
            using var references = new PluginPackageReferences(paths, manager, service);
            references.SetDiscovered([new(Path.Combine(paths.PluginRoot, "Test.Plugin", "2.0.0"), active, PluginState.Disabled, "")], null);
            Require(service.ReferenceError == "" && service.GetPackages().Select(p => p.Package.Id).Order().SequenceEqual(new[] { "Active", "Pending", "Recovery" }));
            var pendingManifest = Path.Combine(paths.PluginRoot, ".management", "staging", token, "Test.Plugin", "3.0.0", "plugin.json");
            File.Delete(pendingManifest);
            references.SetDiscovered([new(Path.Combine(paths.PluginRoot, "Test.Plugin", "2.0.0"), active, PluginState.Disabled, "")], null);
            Require(service.ReferenceError.Contains(pendingManifest) && service.Python.Error.Length != 0 && service.Node.Error.Length != 0);
            Require(manager.Snapshot.Single().Pending?.Kind == PluginChangeKind.Activate);
            WriteManifest(Path.Combine(paths.PluginRoot, ".management", "staging", token), "3.0.0", new PluginDependency("Pending", "1.0.0"));
            references.SetDiscovered([new(Path.Combine(paths.PluginRoot, "Test.Plugin", "2.0.0"), active, PluginState.Disabled, "")], null);
            Require(service.ReferenceError == "" && service.Python.Error == "" && service.Node.Error == "");
            manager.CancelPending("Test.Plugin");
            Require(service.GetPackages().All(p => p.Package.Id != "Pending"));
            references.SetDiscovered([new("broken", null, PluginState.Invalid, "broken")], null);
            Require(service.ReferenceError.Length != 0);
            await service.InstallAsync(Key);
            references.SetDiscovered([], null);
            Require(service.ReferenceError.Contains("Test.Plugin") && !service.GetPackages().Single(p => p.Package == Key).CanRemove);
            await Throws<InvalidOperationException>(() => service.RemoveAsync(Key));
            Require(manager.QueueChange("Test.Plugin", PluginChangeKind.Uninstall, []) is null);
            manager.ApplyPending();
            Require(service.ReferenceError == "" && service.GetPackages().Single(p => p.Package == Key).CanRemove);
        });
        test("failed reference publication disables tool, Python and Node cleanup without undoing management state", async path =>
        {
            var paths = new AppPaths(Path.Combine(path, "app"), Path.Combine(path, "data"));
            using var manager = new PluginManager(paths, new("windows", "win-x64", "1.2", "12.1.2"));
            using var http = Client(Archive()); await using var service = Create(paths.PackageRoot, http, new Probe());
            await service.InstallAsync(Key);
            Require(service.GetPackages().Single().CanRemove && service.Python.Error == "" && service.Node.Error == "");
            using var references = new PluginPackageReferences(paths, manager, service);
            var manifest = new PluginManifest { Id = "Bad.Plugin", Name = "Fixture", Version = "1.0.0",
                Dependencies = [new(Key.Id, Key.Version) { Downloads = [Recipe(Archive()) with { Repository = "invalid" }] }] };
            var record = new PluginRecord(Path.Combine(paths.PluginRoot, manifest.Id, manifest.Version), manifest, PluginState.Disabled, "fixture");
            // Snapshot creation succeeds; publication rejects the invalid recipe while cloning references.
            references.SetDiscovered([record], null);
            Require(service.ReferenceError.Contains("刷新失败") && !service.GetPackages().Single().CanRemove);
            Require(service.Python.Error.Length != 0 && service.Node.Error.Length != 0);
            Require(manager.QueueChange(manifest.Id, PluginChangeKind.Disable, [record]) is null);
            Require(manager.Snapshot.Single().Pending?.Kind == PluginChangeKind.Disable);
            Require(new JsonFileStore<PluginManagementState>(Path.Combine(paths.PluginRoot, ".management", "state.json")).Load().Plugins.Single() == manager.Snapshot.Single());
            await Throws<InvalidOperationException>(() => service.RemoveAsync(Key));
            references.SetDiscovered([new(record.Directory, manifest with { Dependencies = [] }, PluginState.Disabled, "fixture")], null);
            Require(service.ReferenceError == "" && service.Python.Error == "" && service.Node.Error == "");
            Require(service.GetPackages().Single().CanRemove);
        });

        test("current requests ignore staged and recovery recipes but still respect the installed identity on rollback", async path =>
        {
            var paths = new AppPaths(Path.Combine(path, "app"), Path.Combine(path, "data"));
            var bytes = Archive();
            var recipe = Recipe(bytes);
            var other = new PackageReference("Legacy", Key.Version);
            var current = WriteManifest(paths.PluginRoot, "2.0.0",
                new(Key.Id, Key.Version) { Downloads = [recipe] }, new(other.Id, other.Version));
            var previous = WriteManifest(paths.PluginRoot, "1.0.0",
                new(Key.Id, Key.Version) { Downloads = [Recipe(Archive("previous"))] },
                new(other.Id, other.Version) { Downloads = [recipe] });
            var token = Guid.NewGuid().ToString("N");
            WriteManifest(Path.Combine(paths.PluginRoot, ".management", "staging", token), "3.0.0",
                new PluginDependency(Key.Id, Key.Version) { Downloads = [Recipe(Archive("pending"))] });
            var journal = new JsonFileStore<PluginManagementState>(Path.Combine(paths.PluginRoot, ".management", "state.json"));
            var item = new ManagedPlugin { Id = current.Id, Name = current.Name, ActiveVersion = current.Version,
                Recovery = new(previous.Version, Guid.NewGuid().ToString("N"), paths.DataRoot, false),
                Pending = new(PluginChangeKind.Activate, token, paths.DataRoot, "3.0.0", new string('0', 64)) };
            journal.Save(new() { Plugins = [item] });
            var compatibility = new HostCompatibility("windows", "win-x64", "1.2", "12.1.2");
            using var http = new HttpClient(new Handler((request, _) => Task.FromResult(Response(request,
                request.RequestUri!.Host == "api.github.com" ? Release(recipe) : bytes))));

            async Task Request(PluginManifest active, PackageReference available)
            {
                using var manager = new PluginManager(paths, compatibility);
                await using var service = new ExternalPackageService(paths.PackageRoot, "win-x64", http, new Probe(), new Log());
                using var references = new PluginPackageReferences(paths, manager, service);
                references.SetDiscovered([new(Path.Combine(paths.PluginRoot, active.Id, active.Version), active, PluginState.Loaded, "")], null);
                Require(service.ReferenceError == "" && service.GetPackages().All(p => !p.CanRemove));
                using var scope = service.CreateScope(active.Id, [Key, other], default);
                service.ConfirmInstallAsync = (_, _) => Task.FromResult(true);
                if (active == current)
                    await Throws<NotSupportedException>(() => scope.TryRequestAsync(other));
                else
                    await Throws<InvalidDataException>(() => scope.TryRequestAsync(Key));
                using var lease = await scope.TryRequestAsync(available);
                Require(lease is not null && File.Exists(lease.Tools["tool"]));
            }

            await Request(current, Key);
            journal.Save(new() { Plugins = [item with { ActiveVersion = previous.Version, Recovery = null, Pending = null }] });
            await Request(previous, other);
        });

        foreach (var scenario in new[] { "matching", "history only", "other digest", "conflicting tool contracts", "staged only" })
        test("schema 1 tool metadata survives history cleanup without inheriting download rights: " + scenario, async path =>
        {
            var paths = new AppPaths(Path.Combine(path, "app"), Path.Combine(path, "data"));
            var bytes = Archive();
            using var initial = Client(bytes);
            await using (var install = Create(paths.PackageRoot, initial, new Probe())) await install.InstallAsync(Key);
            var directory = Path.Combine(paths.PackageRoot, Key.Id, Key.Version, "win-x64");
            var file = Path.Combine(directory, "receipt.json");
            var legacy = JsonNode.Parse(File.ReadAllText(file))!.AsObject();
            legacy["Schema"] = 1;
            legacy.Remove("Definition");
            var original = legacy.ToJsonString();
            File.WriteAllText(file, original);
            var managed = new List<ManagedPlugin>();
            var discovered = new List<PluginRecord>();
            void AddPlugin(string id, PackageDownload download)
            {
                var current = scenario == "history only" ? WriteVersion(paths.PluginRoot, id, "2.0.0") :
                    WriteVersion(paths.PluginRoot, id, "2.0.0", new PluginDependency(Key.Id, Key.Version));
                discovered.Add(new(Path.Combine(paths.PluginRoot, id, current.Version), current, PluginState.Loaded, ""));
                var token = Guid.NewGuid().ToString("N");
                var staged = scenario == "staged only";
                var root = staged ? Path.Combine(paths.PluginRoot, ".management", "staging", token) : paths.PluginRoot;
                var other = WriteVersion(root, id, staged ? "3.0.0" : "1.0.0",
                    new PluginDependency(Key.Id, Key.Version) { Downloads = [download] });
                managed.Add(new() { Id = id, Name = current.Name, ActiveVersion = current.Version,
                    Recovery = staged ? null : new(other.Version, token, paths.DataRoot, false),
                    Pending = staged ? new(PluginChangeKind.Activate, token, paths.DataRoot, other.Version, new string('0', 64)) : null });
            }
            AddPlugin("Test.Plugin", Recipe(scenario == "other digest" ? Archive("other") : bytes));
            if (scenario == "conflicting tool contracts")
                AddPlugin("Conflicting.Plugin", Recipe(bytes) with
                    { Tools = new Dictionary<string, PackageTool> { ["tool"] = new("bin/tool.exe", "different version prefix") } });
            new JsonFileStore<PluginManagementState>(Path.Combine(paths.PluginRoot, ".management", "state.json"))
                .Save(new() { Plugins = managed.ToArray() });
            var compatibility = new HostCompatibility("windows", "win-x64", "1.2", "12.1.2");
            using var offline = new HttpClient(new Handler((_, _) => throw new Exception("History cannot authorize network access.")));
            var tool = Path.Combine(directory, "bin", "tool.exe");
            using (var manager = new PluginManager(paths, compatibility))
            await using (var service = new ExternalPackageService(paths.PackageRoot, "win-x64", offline, new Probe(), new Log()))
            using (var references = new PluginPackageReferences(paths, manager, service))
            {
                references.SetDiscovered(discovered, null);
                var item = service.GetPackages().Single();
                Require(!item.CanInstall && !item.CanRemove);
                if (scenario is not ("matching" or "history only"))
                {
                    using var unavailable = service.CreateScope("Test.Plugin", [Key], default);
                    await Throws<NotSupportedException>(() => unavailable.TryRequestAsync(Key));
                    Require(File.Exists(tool) && File.ReadAllText(file) == original);
                    return;
                }
                Require(item.IsInstalled && item.Status.Phase == PackagePhase.Ready);
                var upgraded = JsonNode.Parse(File.ReadAllText(file))!;
                Require(upgraded["Schema"]!.GetValue<int>() == 2 &&
                    upgraded["Definition"]!["Sha256"]!.GetValue<string>() == legacy["ArchiveHash"]!.GetValue<string>());
                var plan = manager.GetHistoryCleanup(discovered);
                Require(plan.Single().Versions.SequenceEqual(["1.0.0"]) && manager.QueueHistoryCleanup(plan, discovered) is null);
            }

            using var restartedManager = new PluginManager(paths, compatibility);
            restartedManager.ApplyPending();
            Require(restartedManager.Snapshot.Single() is { Pending: null, Recovery: null, Error: "" } &&
                !Directory.Exists(Path.Combine(paths.PluginRoot, "Test.Plugin", "1.0.0")));
            await using var restarted = new ExternalPackageService(paths.PackageRoot, "win-x64", offline, new Probe(), new Log());
            using var currentReferences = new PluginPackageReferences(paths, restartedManager, restarted);
            currentReferences.SetDiscovered(discovered, null);
            var retained = restarted.GetPackages().Single();
            Require(retained is { IsInstalled: true, CanInstall: false, Status.Phase: PackagePhase.Ready } &&
                retained.CanRemove == (scenario == "history only"));
            if (scenario == "history only")
            {
                using var current = restarted.CreateScope("Test.Plugin", [], default);
                await Throws<InvalidOperationException>(() => current.TryRequestAsync(Key));
                return;
            }
            using var scope = restarted.CreateScope("Test.Plugin", [Key], default);
            using (var lease = await scope.TryRequestAsync(Key)) Require(lease?.Tools["tool"] == tool);
            File.Delete(tool);
            await Throws<InvalidDataException>(() => scope.AcquireAsync(Key));
            await Throws<NotSupportedException>(() => scope.TryRequestAsync(Key));
            Require(restarted.GetPackages().Single() is { CanInstall: false, CanRemove: false });
        });

        test("equivalent GitHub declarations use the caller's own source and still share verified files", async path =>
        {
            var bytes = Archive();
            var recipe = Recipe(bytes);
            var regular = new PackageDependency(Key, "Default.Plugin", "Default", [recipe]);
            var enterprise = new PackageDependency(Key, "Team.Plugin", "Team",
                [recipe with { Source = "https://git.example.com/api/v3/" }]);
            var calls = 0;
            using var http = new HttpClient(new Handler((request, _) =>
            {
                Interlocked.Increment(ref calls);
                Require(request.RequestUri!.Host is "api.github.com" or "github.com");
                return Task.FromResult(Response(request, request.RequestUri.Host == "api.github.com" ? Release(recipe) : bytes));
            }));
            await using var service = new ExternalPackageService(path, "win-x64", http, new Probe(), new Log());
            service.ConfirmInstallAsync = (_, _) => Task.FromResult(true);
            using var team = service.CreateScope(enterprise.PluginId, [Key], default);
            using var standard = service.CreateScope(regular.PluginId, [Key], default);
            service.UpdateReferences(new([regular, enterprise], true));
            await Throws<InvalidOperationException>(() => team.TryRequestAsync(Key));
            Require(calls == 0);
            service.UpdateReferences(new([enterprise, regular], true));
            using var first = await standard.TryRequestAsync(Key);
            using var second = await team.TryRequestAsync(Key);
            Require(first is not null && second?.Directory == first.Directory && calls == 2);
            service.UpdateReferences(new([regular, enterprise with { Downloads = [Recipe(Archive("different"))] }], true));
            await Throws<InvalidDataException>(() => standard.TryRequestAsync(Key));
            Require(calls == 2);
        });

        test("two successful lookups use the reservation owner's source for the prompt and shared download", async path =>
        {
            var bytes = Archive();
            var regular = Recipe(bytes);
            var team = regular with { Source = "https://git.example.com/api/v3/" };
            var both = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var prompt = new TaskCompletionSource<PackageInstallPrompt>(TaskCreationOptions.RunContinuationsAsynchronously);
            var approve = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var lookups = 0; var prompts = 0; var downloads = 0;
            string? downloadedFrom = null;
            using var http = new HttpClient(new Handler(async (request, token) =>
            {
                var uri = request.RequestUri!;
                if (uri.AbsolutePath.Contains("/releases/tags/", StringComparison.Ordinal))
                {
                    if (Interlocked.Increment(ref lookups) == 2) both.TrySetResult();
                    await both.Task.WaitAsync(token);
                    return Response(request, Release(uri.Host == "git.example.com" ? team : regular));
                }
                Interlocked.Increment(ref downloads);
                downloadedFrom = uri.Host;
                return Response(request, bytes);
            }));
            await using var service = new ExternalPackageService(path, "win-x64", http, new Probe(), new Log());
            service.AddSource("Team", team.Source);
            service.UpdateReferences(new([new(Key, "Team", "Team", [team]), new(Key, "Default", "Default", [regular])], true));
            service.ConfirmInstallAsync = (p, _) => { Interlocked.Increment(ref prompts); prompt.TrySetResult(p); return approve.Task; };
            var first = service.TryRequestAsync(Key, "Team");
            var second = service.TryRequestAsync(Key, "Default");
            try
            {
                var chosen = await prompt.Task.WaitAsync(TimeSpan.FromSeconds(5));
                var expected = chosen.RequestedBy == "Team" ? "git.example.com" : "github.com";
                Require(chosen.Definition.DownloadUri.Host == expected);
                var install = service.InstallAsync(Key);
                Require(!install.IsCompleted && downloads == 0);
                approve.SetResult(true);
                using var a = await first;
                using var b = await second;
                await install;
                Require(a is not null && b?.Directory == a.Directory && lookups == 2 && prompts == 1 &&
                    downloads == 1 && downloadedFrom == expected);
            }
            finally { both.TrySetResult(); approve.TrySetResult(false); }
        });

        test("one GitHub endpoint returning 404 does not fail another plugin's concurrent lookup", async path =>
        {
            var bytes = Archive();
            var regular = Recipe(bytes);
            var missing = regular with { Source = "https://git.example.com/api/v3/" };
            var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            using var http = new HttpClient(new Handler(async (request, token) =>
            {
                if (request.RequestUri!.Host != "git.example.com")
                    return Response(request, request.RequestUri.Host == "api.github.com" ? Release(regular) : bytes);
                entered.TrySetResult();
                await release.Task.WaitAsync(token);
                return new HttpResponseMessage(HttpStatusCode.NotFound) { RequestMessage = request };
            }));
            await using var service = new ExternalPackageService(path, "win-x64", http, new Probe(), new Log());
            service.AddSource("Team", missing.Source);
            service.UpdateReferences(new([new(Key, "Team", "Team", [missing]), new(Key, "Default", "Default", [regular])], true));
            service.ConfirmInstallAsync = (prompt, _) => Task.FromResult(prompt.Definition.DownloadUri.Host == "github.com");
            var first = service.TryRequestAsync(Key, "Team");
            try
            {
                await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
                using var lease = await service.TryRequestAsync(Key, "Default").WaitAsync(TimeSpan.FromSeconds(5));
                Require(lease is not null && File.Exists(lease.Tools["tool"]));
            }
            finally { release.TrySetResult(); }
            await Throws<InvalidDataException>(() => first);
            Require(service.GetStatus(Key).Phase == PackagePhase.Ready);
        });

        test("detaching does not wait for a worker publishing references", async path =>
        {
            var paths = new AppPaths(Path.Combine(path, "app"), Path.Combine(path, "data"));
            using var manager = new PluginManager(paths, new("windows", "win-x64", "1.2", "12.1.2"));
            using var http = Client(Archive());
            await using var service = Create(paths.PackageRoot, http, new Probe());
            using var references = new PluginPackageReferences(paths, manager, service);
            var publishing = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            using var release = new ManualResetEventSlim();
            void HoldPublication() { publishing.TrySetResult(); release.Wait(); }
            service.Changed += HoldPublication;
            var worker = Task.Run(() => references.SetDiscovered([], null));
            try
            {
                await publishing.Task.WaitAsync(TimeSpan.FromSeconds(5));
                await Task.Run(references.Dispose).WaitAsync(TimeSpan.FromSeconds(5));
            }
            finally
            {
                service.Changed -= HoldPublication;
                release.Set();
                await worker;
            }
        });
    }

    private static PluginManifest WriteManifest(string root, string version, params PluginDependency[] dependencies) =>
        WriteVersion(root, "Test.Plugin", version, dependencies);

    private static PluginManifest WriteVersion(string root, string id, string version, params PluginDependency[] dependencies)
    {
        var directory = Path.Combine(root, id, version);
        Directory.CreateDirectory(directory);
        var manifest = new PluginManifest { SchemaVersion = 1, Id = id, Name = "Plugin", Version = version,
            ApiVersion = "1.4", UiApiVersion = "1.2", AvaloniaVersion = "12.1.2", EntryAssembly = "plugin.dll",
            EntryType = "Plugin", SupportedPlatforms = ["windows"], Dependencies = dependencies };
        File.WriteAllText(Path.Combine(directory, "plugin.json"), JsonSerializer.Serialize(manifest, new JsonSerializerOptions(JsonSerializerDefaults.Web)));
        return manifest;
    }
}

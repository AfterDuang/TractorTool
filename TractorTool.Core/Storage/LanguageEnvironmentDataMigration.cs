using TractorTool.Core.Packages.Python;
using TractorTool.Core.Packages.Node;
using TractorTool.Core.Packages.Environments;

namespace TractorTool.Core.Storage;

internal sealed class LanguageEnvironmentDataMigration(
    Func<string, PythonMigrationEnvironment, CancellationToken, Task>? rebuildPythonEnvironment,
    Func<string, NodeMigrationEnvironment, CancellationToken, Task>? rebuildNodeEnvironment)
{
    private sealed record RebuildRegion(string Root, List<MigrationEntry>? Entries, Dictionary<string, string>? Hashes,
        PythonMigrationEnvironment? Python, NodeMigrationEnvironment? Node)
    {
        internal Task ValidateAsync(string packageRoot, CancellationToken token) => Python is { } python
            ? PythonEnvironmentService.ValidateMigratedEnvironmentAsync(packageRoot, python, token)
            : NodeEnvironmentService.ValidateMigratedEnvironmentAsync(packageRoot, Node!, token);
    }

    private static IEnumerable<RebuildRegion> RebuildRegions(MigrationTarget marker)
    {
        foreach (var item in marker.PythonRebuilds ?? [])
        {
            if (item?.Environment?.Definition is null) throw new InvalidDataException("依赖迁移记录为空。");
            yield return new(PythonRelativeRoot(item.Environment), item.TargetEntries, item.TargetHashes, item.Environment, null);
        }
        foreach (var item in marker.NodeRebuilds ?? [])
        {
            if (item?.Environment?.Definition is null) throw new InvalidDataException("Node 迁移记录为空。");
            yield return new(NodeRelativeRoot(item.Environment), item.TargetEntries, item.TargetHashes, null, item.Environment);
        }
    }

    internal static MigrationTarget PlanRebuilds(DataMigrationRequest request, MigrationTarget marker, CancellationToken token)
    {
        // A readable environment is not necessarily portable. Validate it before copying any files.
        var packageRoot = Path.Combine(request.Source, "Packages");
        var python = PythonEnvironmentService.ReadMigrationEnvironments(packageRoot, validatePayload: true, token);
        var node = NodeEnvironmentService.ReadMigrationEnvironments(packageRoot, validatePayload: true, token);
        return marker with
        {
            PythonRebuilds = python.Count == 0 ? null : python.Select(e => new MigrationTarget.PythonRebuild(e, null, null)).ToList(),
            NodeRebuilds = node.Count == 0 ? null : node.Select(e => new MigrationTarget.NodeRebuild(e, null, null)).ToList()
        };
    }

    internal MigrationTarget Rebuild(DataMigrationRequest request, MigrationTarget marker,
        IProgress<string>? progress, CancellationToken token)
    {
        ValidateLanguagePlan(marker);
        var packageRoot = Path.Combine(request.Source, "Packages");
        var python = PythonEnvironmentService.ReadMigrationEnvironments(packageRoot, validatePayload: true, token);
        var node = NodeEnvironmentService.ReadMigrationEnvironments(packageRoot, validatePayload: true, token);
        if (python.Count != (marker.PythonRebuilds?.Count ?? 0) || python.Any(environment =>
                marker.PythonRebuilds?.Any(p => p.Environment == environment) != true) ||
            node.Count != (marker.NodeRebuilds?.Count ?? 0) || node.Any(environment =>
                marker.NodeRebuilds?.Any(p => p.Environment == environment) != true))
            throw new IOException("原依赖环境身份已改变，迁移未提交，原数据已保留。");

        marker = RefreshLanguageCopyBaseline(request, marker, progress, token);
        var regions = RebuildRegions(marker).ToArray();
        for (var index = 0; index < regions.Length; index++)
        {
            token.ThrowIfCancellationRequested();
            var item = regions[index];
            if (item.Hashes is not null) continue;
            progress?.Report($"正在重建依赖环境… {index + 1}/{regions.Length}");
            var targetPackages = Path.Combine(request.Target, "Packages");
            if (item.Python is { } pythonEnvironment)
                (rebuildPythonEnvironment ?? throw new InvalidOperationException("当前启动入口未提供 Python 环境迁移能力，原数据已保留。"))
                    (targetPackages, pythonEnvironment, token).GetAwaiter().GetResult();
            else
                (rebuildNodeEnvironment ?? throw new InvalidOperationException("当前启动入口未提供 Node 环境迁移能力，原数据已保留。"))
                    (targetPackages, item.Node!, token).GetAwaiter().GetResult();
            item.ValidateAsync(targetPackages, token).GetAwaiter().GetResult();
            // Keep the copied directory's spelling so the evidence matches the final full inventory on Windows.
            var folder = marker.Cleanup!.First(e => e.IsDirectory && SameRelative(e.Relative, item.Root)).Relative;
            var entries = MigrationFiles.Inventory(request.Target, [folder], token);
            if (!entries.Any(e => SameRelative(e.Relative, item.Root) && e.IsDirectory))
                throw new IOException("依赖重建目标目录缺失，迁移未提交。");
            var hashes = HashEntries(request.Target, entries, token);
            marker = item.Python is { } originalPython
                ? marker with { PythonRebuilds = marker.PythonRebuilds!.Select(p => p.Environment == originalPython
                    ? p with { TargetEntries = entries, TargetHashes = hashes } : p).ToList() }
                : marker with { NodeRebuilds = marker.NodeRebuilds!.Select(p => p.Environment == item.Node
                    ? p with { TargetEntries = entries, TargetHashes = hashes } : p).ToList() };
            marker.Save(request);
        }
        // A rebuild may download or take time. Recheck source and ordinary copies before commit.
        VerifyLanguageCopyBaseline(request, marker, token);
        using var verified = OpenRebuiltTargets(request, marker, token);
        return marker;
    }

    private static void ValidateLanguagePlan(MigrationTarget marker)
    {
        if (!marker.HasRebuilds) return;
        if (marker.PythonRebuilds is { Count: < 1 or > 4096 } || marker.NodeRebuilds is { Count: < 1 or > 4096 } || marker.Cleanup is null || marker.TargetHashes is null)
            throw new InvalidDataException("依赖迁移记录缺少完整的原始复制证据。");
        var roots = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in RebuildRegions(marker))
        {
            if (item.Python is { } python) PythonEnvironmentDefinitions.Validate(python.Definition);
            else NodeEnvironmentDefinitions.Validate(item.Node!.Definition);
            var root = item.Root;
            if (!roots.Add(root) || !marker.Cleanup.Any(e => e.IsDirectory && SameRelative(e.Relative, root)) ||
                (item.Entries is null) != (item.Hashes is null))
                throw new InvalidDataException("依赖迁移区域无效、重复或缺少校验证据。");
            if (item.Entries is not null)
            {
                var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                if (!item.Entries.Any(e => e.IsDirectory && SameRelative(e.Relative, root)))
                    throw new InvalidDataException("依赖重建清单缺少环境根目录。");
                foreach (var entry in item.Entries)
                    if (entry is null || !Under(root, entry.Relative) || !SafeRelative(entry.Relative) ||
                        !paths.Add(entry.Relative) || entry.Length < 0 || !entry.IsDirectory &&
                        (!item.Hashes!.TryGetValue(entry.Relative, out var hash) || !EnvironmentPolicy.IsHash(hash)))
                        throw new InvalidDataException("依赖重建清单路径或摘要无效。");
                if (item.Hashes!.Count != item.Entries.Count(e => !e.IsDirectory))
                    throw new InvalidDataException("依赖重建清单与摘要数量不一致。");
            }
        }
    }

    private static string PythonRelativeRoot(PythonMigrationEnvironment environment)
    {
        var expected = Path.Combine("uv", "Environments", environment.Definition.PluginId, environment.Definition.Identity);
        if (!SafeRelative(environment.RelativeDirectory) || !SameRelative(environment.RelativeDirectory, expected))
            throw new InvalidDataException("依赖迁移只能重建已登记的独立环境目录。");
        return Path.Combine("Packages", expected);
    }

    private static bool SafeRelative(string relative) => !string.IsNullOrWhiteSpace(relative) &&
        !Path.IsPathRooted(relative) && !relative.Contains(':') && !relative.Contains('\0') &&
        (Path.AltDirectorySeparatorChar == Path.DirectorySeparatorChar || !relative.Contains(Path.AltDirectorySeparatorChar)) &&
        relative.Split(Path.DirectorySeparatorChar).All(p => p is not ("" or "." or "..") && p.IndexOfAny(Path.GetInvalidFileNameChars()) < 0);

    private static bool SameRelative(string left, string right) => string.Equals(left, right,
        OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);
    private static bool Under(string root, string relative) => SameRelative(relative, root) ||
        relative.StartsWith(root + Path.DirectorySeparatorChar, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);

    private static string NodeRelativeRoot(NodeMigrationEnvironment environment)
    {
        var expected = Path.Combine("Node", "Environments", environment.Definition.PluginId, environment.Definition.Identity);
        if (!SafeRelative(environment.RelativeDirectory) || !SameRelative(environment.RelativeDirectory, expected))
            throw new InvalidDataException("Node 迁移只能重建已登记的独立环境目录。");
        return Path.Combine("Packages", expected);
    }

    internal static bool IsRebuildPath(MigrationTarget marker, string relative) =>
        RebuildRegions(marker).Any(item => Under(item.Root, relative));

    private static Dictionary<string, string> HashEntries(string root, IEnumerable<MigrationEntry> entries, CancellationToken token)
    {
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        var buffer = new byte[1024 * 1024];
        foreach (var entry in entries.Where(e => !e.IsDirectory))
        {
            token.ThrowIfCancellationRequested();
            var path = Path.Combine(root, entry.Relative); DataDirectories.CheckPath(path);
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            if (stream.Length != entry.Length) throw new IOException("依赖环境文件在校验时发生变化：" + entry.Relative);
            result.Add(entry.Relative, Convert.ToHexString(MigrationFiles.Hash(stream, buffer, token)));
        }
        return result;
    }

    private static MigrationTarget RefreshLanguageCopyBaseline(DataMigrationRequest request, MigrationTarget marker,
        IProgress<string>? progress, CancellationToken token)
    {
        var current = MigrationFiles.Inventory(request.Source, token, includeCache: true).ToDictionary(e => e.Relative, StringComparer.Ordinal);
        var original = marker.Cleanup!.ToDictionary(e => e.Relative, StringComparer.Ordinal);
        foreach (var entry in original.Values.Where(e => MigrationFiles.RequiresCopy(e.Relative)))
            if (!current.TryGetValue(entry.Relative, out var now) || entry != now)
                throw new IOException("原有数据在依赖环境迁移期间发生变化，未切换数据目录。");
        if (current.Values.Any(e => !original.ContainsKey(e.Relative) && IsRebuildPath(marker, e.Relative)))
            throw new IOException("原依赖环境出现未登记文件，未切换数据目录。");

        var buffer = new byte[1024 * 1024];
        foreach (var entry in original.Values.Where(e => !e.IsDirectory && MigrationFiles.RequiresCopy(e.Relative)))
            MigrationFiles.VerifySource(request, entry.Relative, marker.TargetHashes!, buffer, token);

        // A failed startup may add logs or refresh disposable caches. Reuse the non-overwriting
        // copy transaction for ordinary files; rebuilt regions retain their original evidence.
        var refreshed = MigrationFiles.CopyAndVerify(request, marker, progress, token, relative => IsRebuildPath(marker, relative));
        if (refreshed.Cleanup!.Count != current.Count ||
            refreshed.Cleanup.Any(e => !current.TryGetValue(e.Relative, out var before) || e != before) ||
            marker.TargetHashes!.Any(p => !refreshed.TargetHashes!.TryGetValue(p.Key, out var hash) || hash != p.Value))
            throw new IOException("原数据在重试复制期间发生变化，未切换数据目录。");
        refreshed.Save(request);
        return refreshed;
    }

    private static void VerifyLanguageCopyBaseline(DataMigrationRequest request, MigrationTarget marker, CancellationToken token)
    {
        MigrationTarget.ValidateContents(request, allowCache: true, allowCopyTemp: false);
        var cleanup = marker.Cleanup!;
        if (!cleanup.SequenceEqual(MigrationFiles.Inventory(request.Source, token, includeCache: true)))
            throw new IOException("原数据在依赖环境迁移期间发生变化，未切换数据目录。");
        var sourceFiles = cleanup.Where(e => !e.IsDirectory && MigrationFiles.RequiresCopy(e.Relative)).ToArray();
        if (marker.TargetHashes!.Count != sourceFiles.Length)
            throw new InvalidDataException("依赖迁移缺少原文件摘要。");
        var buffer = new byte[1024 * 1024];
        foreach (var entry in sourceFiles)
            MigrationFiles.VerifySource(request, entry.Relative, marker.TargetHashes, buffer, token);

        var expected = cleanup.Where(e => MigrationFiles.RequiresCopy(e.Relative) && !IsRebuildPath(marker, e.Relative))
            .ToDictionary(e => e.Relative, StringComparer.Ordinal);
        var actual = MigrationFiles.Inventory(request.Target, token).Where(e => !IsRebuildPath(marker, e.Relative)).ToArray();
        if (expected.Count != actual.Length || actual.Any(e => !expected.TryGetValue(e.Relative, out var original) ||
            original.IsDirectory != e.IsDirectory || original.Length != e.Length))
            throw new IOException("迁移目标的普通文件发生变化，已保留原数据。");
        foreach (var entry in actual.Where(e => !e.IsDirectory))
        {
            token.ThrowIfCancellationRequested();
            var path = Path.Combine(request.Target, entry.Relative); DataDirectories.CheckPath(path);
            using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            if (!marker.TargetHashes.TryGetValue(entry.Relative, out var expectedHash) ||
                Convert.ToHexString(MigrationFiles.Hash(file, buffer, token)) != expectedHash)
                throw new IOException("迁移目标的普通文件摘要发生变化：" + entry.Relative);
        }
    }

    internal static IDisposable OpenRebuiltTargets(DataMigrationRequest request, MigrationTarget marker, CancellationToken token)
    {
        var result = new VerifiedLanguageTargets();
        try
        {
            ValidateLanguagePlan(marker);
            if (!marker.HasRebuilds) return result;
            var actual = MigrationFiles.Inventory(request.Target, token);
            var buffer = new byte[1024 * 1024];
            foreach (var rebuilt in RebuildRegions(marker))
            {
                if (rebuilt.Entries is null || rebuilt.Hashes is null)
                    throw new InvalidDataException("依赖环境尚未完成重建，原数据已保留。");
                var root = rebuilt.Root;
                if (!rebuilt.Entries.SequenceEqual(actual.Where(e => Under(root, e.Relative))))
                    throw new IOException("依赖重建环境出现新增、缺失或变化文件，原数据已保留。");
                rebuilt.ValidateAsync(Path.Combine(request.Target, "Packages"), token)
                    .GetAwaiter().GetResult();
                foreach (var entry in rebuilt.Entries.Where(e => !e.IsDirectory))
                {
                    token.ThrowIfCancellationRequested();
                    var path = Path.Combine(request.Target, entry.Relative); DataDirectories.CheckPath(path);
                    var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
                    result.Files.Add(stream);
                    if (stream.Length != entry.Length || Convert.ToHexString(MigrationFiles.Hash(stream, buffer, token)) != rebuilt.Hashes[entry.Relative])
                        throw new IOException("依赖重建环境与已保存摘要不一致，原数据已保留：" + entry.Relative);
                }
            }
            return result;
        }
        catch { result.Dispose(); throw; }
    }

    private sealed class VerifiedLanguageTargets : IDisposable
    {
        internal List<FileStream> Files { get; } = [];
        public void Dispose() { foreach (var file in Files) file.Dispose(); }
    }
}

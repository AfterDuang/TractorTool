using TractorTool.Core.Plugins;

namespace TractorTool.Core.Storage;

internal static class MigrationSourceCleanup
{
    internal static string? Clean(DataMigrationRequest request, MigrationTarget marker, PluginManager manager,
        IProgress<string>? progress, CancellationToken token)
    {
        if (marker.Cleanup is not { } cleanup)
        {
            if (marker.TargetHashes is not null) throw new InvalidDataException("迁移清理清单缺失，已停止清理。");
            return "迁移已完成。旧版本未记录清理清单，原目录已保留，请确认新数据完整后自行清理：" + request.Source;
        }
        var expected = new Dictionary<string, MigrationEntry>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in cleanup)
        {
            var full = AppPaths.Absolute(Path.Combine(request.Source, entry.Relative));
            var relative = Path.GetRelativePath(request.Source, full);
            if (Path.IsPathRooted(entry.Relative) || relative != entry.Relative ||
                !DataDirectories.OwnedNames.Contains(relative.Split(Path.DirectorySeparatorChar)[0], StringComparer.Ordinal) ||
                !expected.TryAdd(relative, entry))
                throw new InvalidDataException("迁移清理清单无效，旧数据已保留。");
        }
        // Cache and unfinished downloads were never copied. Their cleanup evidence is size and timestamp only.
        var sourceExists = DataDirectories.Exists(request.Source);
        var remaining = sourceExists ? MigrationFiles.Inventory(request.Source, token, includeCache: true) : [];
        var remainingPaths = remaining.Select(e => e.Relative).ToHashSet(StringComparer.Ordinal);
        foreach (var entry in remaining)
            if (!expected.TryGetValue(entry.Relative, out var original) || original != entry)
                throw new IOException("旧目录出现新增或变化的数据，已停止清理并保留剩余内容：" + entry.Relative);
        // Previously deleted source files can only be verified against evidence saved before cleanup.
        var buffer = new byte[1024 * 1024];
        var hashes = marker.TargetHashes ?? new Dictionary<string, string>(StringComparer.Ordinal);
        var saveHashes = marker.TargetHashes is null;
        if (!saveHashes && hashes.Count != cleanup.Count(e => !e.IsDirectory && MigrationFiles.RequiresCopy(e.Relative)))
            throw new InvalidDataException("迁移清单与目标摘要的文件数量不一致，已停止清理。");
        // Generated environment files have different paths/content after rebuilding. Their target
        // evidence is independent of the original source hashes, and stays read-locked until cleanup ends.
        using var rebuiltTargets = LanguageEnvironmentDataMigration.OpenRebuiltTargets(request, marker, token);
        foreach (var entry in cleanup)
        {
            token.ThrowIfCancellationRequested();
            if (!MigrationFiles.RequiresCopy(entry.Relative)) continue;
            if (LanguageEnvironmentDataMigration.IsRebuildPath(marker, entry.Relative))
            {
                if (!entry.IsDirectory && remainingPaths.Contains(entry.Relative))
                    MigrationFiles.VerifySource(request, entry.Relative, hashes, buffer, token);
                continue;
            }
            var output = Path.Combine(request.Target, entry.Relative);
            DataDirectories.CheckPath(output);
            if (entry.IsDirectory)
            {
                if (!DataDirectories.Exists(output)) throw new IOException("目标目录缺失，旧数据已保留：" + entry.Relative);
                continue;
            }
            hashes.TryGetValue(entry.Relative, out var expectedHash);
            if (marker.TargetHashes is not null && string.IsNullOrEmpty(expectedHash))
                throw new InvalidDataException("迁移清单缺少目标摘要：" + entry.Relative);
            using var copy = OpenVerifiedCopy(request, entry.Relative, remainingPaths.Contains(entry.Relative),
                expectedHash, manager, buffer, token, out var targetHash, allowRebind: true);
            if (targetHash != expectedHash)
            {
                hashes[entry.Relative] = targetHash;
                saveHashes = true;
            }
        }
        // Freeze migrated legacy evidence and any rewritten rollback metadata before the first deletion.
        if (saveHashes) (marker with { TargetHashes = hashes }).Save(request);
        if (!sourceExists) return null;
        progress?.Report("正在清理旧应用数据…");
        var deleted = 0;
        var lastPercent = -1;
        // Missing entries are already cleaned. Delete children first, never recurse through links.
        foreach (var entry in remaining.OrderByDescending(e => e.Relative.Length))
        {
            token.ThrowIfCancellationRequested();
            var path = Path.Combine(request.Source, entry.Relative);
            DataDirectories.CheckPath(path);
            if (entry.IsDirectory) Directory.Delete(path, recursive: false);
            else
            {
                // Keep the verified target read-locked through deletion; earlier files may take time to clean.
                var rebuilt = LanguageEnvironmentDataMigration.IsRebuildPath(marker, entry.Relative);
                using var copy = MigrationFiles.RequiresCopy(entry.Relative) && !rebuilt
                    ? OpenVerifiedCopy(request, entry.Relative, true, hashes[entry.Relative], manager, buffer, token, out _)
                    : null;
                if (rebuilt) MigrationFiles.VerifySource(request, entry.Relative, hashes, buffer, token);
                var current = new FileInfo(path);
                if (current.Length != entry.Length || current.LastWriteTimeUtc != entry.Modified)
                    throw new IOException("旧文件在清理过程中发生变化，已保留：" + entry.Relative);
                File.Delete(path);
            }
            var percent = (int)(++deleted * 100L / remaining.Count);
            if (percent != lastPercent) { lastPercent = percent; progress?.Report($"正在清理旧应用数据… {percent}%"); }
        }
        token.ThrowIfCancellationRequested();
        if (MigrationFiles.Inventory(request.Source, token, includeCache: true).Count != 0)
            throw new IOException("旧目录在清理过程中出现新内容，已保留；请确认后重启。");
        return null;
    }

    private static FileStream OpenVerifiedCopy(DataMigrationRequest request, string relative, bool hasSource, string? expectedHash,
        PluginManager manager, byte[] buffer, CancellationToken token, out string targetHash, bool allowRebind = false)
    {
        var input = Path.Combine(request.Source, relative);
        var output = Path.Combine(request.Target, relative);
        DataDirectories.CheckPath(output);
        var copy = new FileStream(output, FileMode.Open, FileAccess.Read, FileShare.Read);
        try
        {
            targetHash = Convert.ToHexString(MigrationFiles.Hash(copy, buffer, token));
            if (hasSource)
            {
                DataDirectories.CheckPath(input);
                using var original = new FileStream(input, FileMode.Open, FileAccess.Read, FileShare.Read);
                var sourceHash = Convert.ToHexString(MigrationFiles.Hash(original, buffer, token));
                if (expectedHash is not null && expectedHash != targetHash && (!allowRebind || expectedHash != sourceHash))
                    throw new IOException("迁移文件与已保存的摘要不一致：" + relative);
                if (sourceHash != targetHash && !manager.IsReboundRecoveryMetadata(request.Source, request.Target, relative))
                    throw new IOException("目标副本与旧数据不一致，已停止清理：" + relative);
            }
            else if (expectedHash is null)
                throw new IOException("旧版迁移清单没有文件摘要，请从备份恢复原文件，再重新启动：" + input);
            else if (targetHash != expectedHash)
                throw new IOException("迁移目标文件与已保存的摘要不一致：" + relative);
            return copy;
        }
        catch { copy.Dispose(); throw; }
    }
}

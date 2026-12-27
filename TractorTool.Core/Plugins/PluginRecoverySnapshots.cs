using TractorTool.Core.Storage;
using RecoveryMetadata = TractorTool.Core.Plugins.PluginManager.RecoveryMetadata;

namespace TractorTool.Core.Plugins;

// Snapshots belong to the data root. Only PluginManager commits the corresponding plugin selection.
internal static class PluginRecoverySnapshots
{
    private static readonly StringComparison PathComparison =
        OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

    private static string BackupPath(string dataRoot, string token) =>
        PluginFiles.Under(dataRoot, "Data", ".plugin-backups", token);

    internal static PluginRecovery Backup(string dataRoot, ManagedPlugin item, string token)
    {
        var root = BackupPath(dataRoot, token);
        var metadata = new JsonFileStore<RecoveryMetadata>(PluginFiles.Under(root, "snapshot.json"));
        if (File.Exists(metadata.FilePath))
        {
            var saved = metadata.Load();
            if (saved.Id != item.Id || saved.Version != item.ActiveVersion || saved.DataRoot != dataRoot)
                throw new InvalidDataException("插件备份归属不匹配。");
            if (PluginFiles.Digest(PluginFiles.Under(root, "saved")) != saved.Digest) throw new IOException("插件备份内容已改变。");
            return new(item.ActiveVersion!, token, dataRoot, saved.HadData);
        }
        var data = PluginFiles.Under(dataRoot, "Data", "Plugins", item.Id);
        var destination = PluginFiles.Under(root, "saved");
        // An interrupted backup has not yet authorized activation. Restart it from still-active data.
        var hadData = DataDirectories.Exists(data);
        PluginFiles.Delete(root, destination);
        if (hadData) PluginFiles.Copy(data, destination); else Directory.CreateDirectory(destination);
        var digest = PluginFiles.Digest(destination);
        if (hadData && PluginFiles.Digest(data) != digest) throw new IOException("插件数据备份校验失败。");
        metadata.Save(new() { Id = item.Id, Version = item.ActiveVersion!, DataRoot = dataRoot, HadData = hadData, Digest = digest });
        return new(item.ActiveVersion!, token, dataRoot, hadData);
    }

    internal static void ValidateCancellation(string dataRoot, string id, PluginRecovery recovery)
    {
        if (!string.Equals(recovery.DataRoot, dataRoot, PathComparison)) throw new IOException("恢复记录属于其他数据目录。");
        var root = BackupPath(dataRoot, recovery.Token);
        if (PluginFiles.PathPresent(PluginFiles.Under(root, "before-rollback")) || PluginFiles.PathPresent(PluginFiles.Under(root, "restore-ready")))
            throw new IOException("回退已有数据交换记录，不能取消变更。");
        _ = PluginFiles.DirectoryPresent(PluginFiles.Under(root, "restore"));
        _ = PluginFiles.DirectoryPresent(PluginFiles.Under(dataRoot, "Data", "Plugins", id));
    }

    internal static void Restore(string dataRoot, string id, PluginRecovery recovery, bool? destructiveStarted, Action beforeDataMove)
    {
        if (!string.Equals(AppPaths.Absolute(recovery.DataRoot), dataRoot, PathComparison))
            throw new InvalidOperationException("回退必须使用更新时的数据根目录；未覆盖当前配置。");
        var root = BackupPath(dataRoot, recovery.Token);
        var snapshot = new JsonFileStore<RecoveryMetadata>(PluginFiles.Under(root, "snapshot.json")).Load();
        var saved = PluginFiles.Under(root, "saved");
        if (snapshot.Id != id || snapshot.Version != recovery.Version || snapshot.DataRoot != dataRoot || PluginFiles.Digest(saved) != snapshot.Digest)
            throw new InvalidDataException("插件恢复快照无效。");
        var data = PluginFiles.Under(dataRoot, "Data", "Plugins", id);
        var work = PluginFiles.Under(root, "restore");
        var displaced = PluginFiles.Under(root, "before-rollback");
        var journal = PluginFiles.Under(root, "restore-ready");
        var ready = File.Exists(journal);
        if (!ready)
        {
            PluginFiles.Delete(root, work);
            PluginFiles.Copy(saved, work);
        }
        if (!ready || PluginFiles.DirectoryPresent(work))
        {
            if (PluginFiles.Digest(work) != snapshot.Digest)
                throw new InvalidDataException("回退工作副本与恢复快照不一致，保留全部数据等待处理。");
            if (!ready)
            {
                using var marker = new FileStream(journal, FileMode.CreateNew, FileAccess.Write, FileShare.None);
                marker.Flush(true);
            }
            beforeDataMove();
            if (PluginFiles.DirectoryPresent(data))
            {
                if (PluginFiles.DirectoryPresent(displaced)) throw new IOException("回退路径有冲突，保留全部数据等待处理。");
                _ = PluginFiles.Files(data).ToArray();
                Directory.Move(data, displaced);
            }
            Directory.CreateDirectory(Path.GetDirectoryName(data)!);
            Directory.Move(work, data);
        }
        else if (!(destructiveStarted == true || destructiveStarted is null && PluginFiles.DirectoryPresent(displaced)) ||
            !PluginFiles.DirectoryPresent(data) || PluginFiles.Digest(data) != snapshot.Digest)
            throw new IOException("无法确认回退数据已完整就位，保留恢复记录与全部数据。");
    }

    internal static bool IsReboundMetadata(IReadOnlyList<ManagedPlugin> plugins, string source, string target, string relative)
    {
        foreach (var item in plugins)
        {
            // Uninstalled recovery files are opaque archives and must remain byte-for-byte unchanged.
            if (item.ActiveVersion is null) continue;
            if (item.Recovery is not { } recovery || !string.Equals(recovery.DataRoot, target, PathComparison)) continue;
            var metadata = Path.Combine("Data", ".plugin-backups", recovery.Token, "snapshot.json");
            var backup = string.Equals(relative, metadata + ".bak", PathComparison);
            if (!backup && !string.Equals(relative, metadata, PathComparison)) continue;
            var before = new JsonFileStore<RecoveryMetadata>(PluginFiles.Under(source, relative)).Load();
            var after = new JsonFileStore<RecoveryMetadata>(PluginFiles.Under(target, relative)).Load();
            // Rebinding changes only DataRoot; .bak may still name an earlier migration root.
            return before.Id == item.Id && before.Version == recovery.Version && before.HadData == recovery.HadData &&
                (backup || string.Equals(before.DataRoot, source, PathComparison)) &&
                (string.Equals(after.DataRoot, target, PathComparison) || backup && string.Equals(after.DataRoot, source, PathComparison)) &&
                (before with { DataRoot = after.DataRoot }) == after;
        }
        return false;
    }

    // Validation runs before the bootstrap switch. Commit can resume after any individual metadata write.
    internal static ManagedPlugin[] Rebind(ManagedPlugin[] plugins, string source, string target, bool commit,
        IReadOnlySet<string>? sourceFiles, CancellationToken token)
    {
        var next = plugins.ToArray();
        for (var i = 0; i < next.Length; i++)
        {
            token.ThrowIfCancellationRequested();
            var item = next[i];
            if (item.Recovery is not { } recovery) continue;
            var fromSource = string.Equals(recovery.DataRoot, source, PathComparison);
            if (!fromSource && (!commit || !string.Equals(recovery.DataRoot, target, PathComparison))) continue;
            if (item.ActiveVersion is null)
            {
                // Preserve failed recovery evidence without treating an uninstalled archive as executable rollback state.
                next[i] = item with { Recovery = recovery with { DataRoot = target } };
                continue;
            }
            var root = BackupPath(target, recovery.Token);
            var metadata = new JsonFileStore<RecoveryMetadata>(PluginFiles.Under(root, "snapshot.json"));
            // Reused target paths can retain references to a deleted profile. The persisted
            // source inventory distinguishes those from snapshots lost during finalization.
            if (!fromSource && sourceFiles is not null && !sourceFiles.Contains(Path.GetRelativePath(target, metadata.FilePath)))
            {
                next[i] = item with { Recovery = null };
                continue;
            }
            if (new FileInfo(metadata.FilePath).Attributes == (FileAttributes)(-1))
                throw new InvalidDataException($"迁移后的插件回退快照无效：{item.Id}，缺少快照文件：{metadata.FilePath}");
            var saved = metadata.Load();
            if (saved.Id != item.Id || saved.Version != recovery.Version || saved.HadData != recovery.HadData ||
                (!string.Equals(saved.DataRoot, source, PathComparison) && !string.Equals(saved.DataRoot, target, PathComparison)) ||
                PluginFiles.Digest(PluginFiles.Under(root, "saved"), token) != saved.Digest)
                throw new InvalidDataException("迁移后的插件回退快照无效：" + item.Id);
            token.ThrowIfCancellationRequested();
            if (commit && saved.DataRoot != target)
            {
                PluginFiles.Under(root, "snapshot.json.bak");
                metadata.Save(saved with { DataRoot = target });
            }
            next[i] = item with { Recovery = recovery with { DataRoot = target } };
        }
        return next;
    }
}

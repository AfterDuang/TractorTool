using System.Text.Json;

namespace TractorTool.Core.Plugins;

// Operates on the installation volume while PluginManager holds the management lock.
internal sealed class PluginInstallation(string pluginRoot, HostCompatibility compatibility)
{
    internal string ManagementRoot { get; } = PluginFiles.Under(pluginRoot, ".management");

    internal FileStream AcquireLease()
    {
        Directory.CreateDirectory(pluginRoot);
        var leasePath = PluginFiles.Under(pluginRoot, ".installation.lock");
        try
        {
            return File.Exists(leasePath)
                ? new FileStream(leasePath, FileMode.Open, FileAccess.Read, FileShare.None)
                : new FileStream(leasePath, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        { throw new IOException($"插件目录被其他实例占用或不可访问：{pluginRoot}。请退出使用此软件目录的其他实例。", ex); }
    }

    internal string VersionPath(string id, string version) => PluginFiles.Under(pluginRoot, id, version);
    private string StagePath(string token) => PluginFiles.Under(ManagementRoot, "staging", token);
    private string RemovalPath(string token) => PluginFiles.Under(ManagementRoot, "removed", token);

    internal bool HasRemoval(string token) => PluginFiles.PathPresent(RemovalPath(token));
    internal void DeleteRemoval(string token) => PluginFiles.Delete(ManagementRoot, RemovalPath(token));

    internal void RequireEmptyPluginDirectory(string id)
    {
        var directory = PluginFiles.Under(pluginRoot, id);
        if (Directory.Exists(directory) && Directory.EnumerateFileSystemEntries(directory).Any())
            throw new InvalidDataException("相同 ID 的目录含未能识别的插件；请先修复清单或移走冲突副本。");
    }

    internal bool VersionExists(PluginManifest manifest)
    {
        var path = VersionPath(manifest.Id, manifest.Version);
        return Directory.Exists(path) || File.Exists(path);
    }

    internal void ValidateVersion(string id, string version) =>
        PluginFiles.ValidatePackage(VersionPath(id, version), compatibility);

    // The state commit transfers ownership of this staging directory to the pending request.
    internal string? StageArchive(string archivePath, Func<PluginManifest, string, string?> queue)
    {
        var token = Guid.NewGuid().ToString("N");
        var stage = StagePath(token);
        var queued = false;
        try
        {
            var manifest = PluginFiles.Extract(archivePath, stage, compatibility);
            var conflict = queue(manifest, token);
            queued = conflict is null;
            return conflict;
        }
        finally
        {
            // Staging is never discovered. Leave inaccessible partial files for diagnosis.
            if (!queued)
                try { PluginFiles.Delete(ManagementRoot, stage); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }

    internal PendingPluginChange PrepareActivation(PluginManifest manifest, string token, string dataRoot)
    {
        var staged = PluginFiles.Under(StagePath(token), manifest.Id, manifest.Version);
        return new(PluginChangeKind.Activate, token, dataRoot, manifest.Version, PluginFiles.Digest(staged));
    }

    internal PluginRecovery? Activate(ManagedPlugin item, string dataRoot)
    {
        var pending = item.Pending!;
        var staged = PluginFiles.Under(StagePath(pending.Token), item.Id, pending.Version!);
        var target = VersionPath(item.Id, pending.Version!);
        var package = Directory.Exists(staged) ? staged : target; // Resume after a committed directory move.
        PluginFiles.ValidatePackage(package, compatibility);
        if (PluginFiles.Digest(package) != pending.Digest) throw new InvalidDataException("待安装包内容已改变。");
        var recovery = item.ActiveVersion is null ? null : PluginRecoverySnapshots.Backup(dataRoot, item, pending.Token);
        if (Directory.Exists(staged))
        {
            if (Directory.Exists(target)) throw new IOException("目标版本已存在，拒绝覆盖。");
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            Directory.Move(staged, target);
        }
        return recovery;
    }

    internal void CleanPendingActivation(ManagedPlugin item)
    {
        var pending = item.Pending!;
        var staged = StagePath(pending.Token);
        var stagedVersion = PluginFiles.Under(staged, item.Id, pending.Version!);
        var target = VersionPath(item.Id, pending.Version!);
        _ = PluginFiles.DirectoryPresent(staged);
        var stagedVersionPresent = PluginFiles.DirectoryPresent(stagedVersion);
        if (PluginFiles.DirectoryPresent(target))
        {
            if (item.ActiveVersion == pending.Version || stagedVersionPresent ||
                PluginFiles.Digest(target) != pending.Digest)
                throw new InvalidDataException("无法确认待安装代码的清理归属，代码与变更请求已保留，需要人工核对。请通过插件页“打开目录”或资源管理器按下方路径定位，退出软件并备份相关目录，" +
                    "核对原安装包与变更记录后再处理；不要直接删除管理记录。" +
                    $"\n目标版本目录：{target}\n暂存版本目录（若存在）：{stagedVersion}\n管理记录目录：{ManagementRoot}");
            // Move back before deleting: interrupted deletion can retry in the same staging tree without a full digest.
            Directory.CreateDirectory(Path.GetDirectoryName(stagedVersion)!);
            Directory.Move(target, stagedVersion);
        }
        PluginFiles.Delete(ManagementRoot, staged);
    }

    internal void Uninstall(ManagedPlugin item, Action beforeMove)
    {
        var source = PluginFiles.Under(pluginRoot, item.Id);
        var trash = RemovalPath(item.Pending!.Token);
        if (PluginFiles.DirectoryPresent(source))
        {
            _ = PluginFiles.Files(source).ToArray();
            Directory.CreateDirectory(Path.GetDirectoryName(trash)!);
            beforeMove();
            Directory.Move(source, trash);
        }
        // A persistent tombstone prevents an old package from being implicitly re-adopted.
        // Delete only code in the transaction trash; user data and recovery snapshots are retained.
        PluginFiles.Delete(ManagementRoot, trash);
    }

    internal PluginHistoryCleanup PreviewHistoryCleanup(ManagedPlugin item)
    {
        RequireVersionIdentity(item.Id, item.ActiveVersion!, allowMissingManifest: false);
        var versions = new HashSet<string>(StringComparer.Ordinal);
        if (item.Recovery is { } recovery && recovery.Version != item.ActiveVersion)
        {
            RequireVersionIdentity(item.Id, recovery.Version, allowMissingManifest: true);
            versions.Add(recovery.Version);
        }
        var root = PluginFiles.Under(pluginRoot, item.Id);
        foreach (var directory in Directory.EnumerateDirectories(root))
        {
            var name = Path.GetFileName(directory);
            if (name == item.ActiveVersion || name == item.Recovery?.Version || !Version.TryParse(name, out var version) ||
                version.Build < 0 || version.Revision >= 0 || version.ToString(3) != name) continue;
            var path = VersionPath(item.Id, name);
            // Unknown directories without a manifest are not owned merely because their name looks like a version.
            if (!PluginFiles.PathPresent(PluginFiles.Under(path, "plugin.json"))) continue;
            RequireVersionIdentity(item.Id, name, allowMissingManifest: false);
            versions.Add(name);
        }
        return new(item.Id, item.Name, item.ActiveVersion!, item.Recovery?.Version,
            Array.AsReadOnly(versions.OrderBy(Version.Parse).ToArray()));
    }

    private void RequireVersionIdentity(string id, string version, bool allowMissingManifest)
    {
        var directory = VersionPath(id, version);
        if (!PluginFiles.DirectoryPresent(directory))
        {
            if (allowMissingManifest) return;
            throw new DirectoryNotFoundException("插件版本目录不可用：" + directory);
        }
        var manifest = PluginFiles.Under(directory, "plugin.json");
        if (allowMissingManifest && !PluginFiles.PathPresent(manifest)) return;
        // Cleanup needs ownership, not compatibility with today's SDK or dependency toolchain.
        using var stream = File.OpenRead(manifest);
        if (stream.Length > 128 * 1024) throw new InvalidDataException("历史插件清单超过 128 KiB：" + manifest);
        using var reader = new StreamReader(stream);
        try
        {
            var manifestIdentity = JsonSerializer.Deserialize<PluginManifest>(reader.ReadToEnd(), ManifestValidator.Json);
            if (manifestIdentity?.Id != id || manifestIdentity.Version != version)
                throw new InvalidDataException("历史插件清单与目录归属不一致：" + directory);
        }
        catch (JsonException ex) { throw new InvalidDataException($"历史插件清单无法读取：{manifest}。{ex.Message}", ex); }
    }

    internal void CleanHistory(ManagedPlugin item, Action beforeMove)
    {
        var pending = item.Pending!;
        RequireVersionIdentity(item.Id, item.ActiveVersion!, allowMissingManifest: false);
        var trash = RemovalPath(pending.Token);
        var started = pending.DestructiveStarted == true;
        foreach (var version in pending.HistoryVersions!)
        {
            var source = VersionPath(item.Id, version);
            var target = PluginFiles.Under(trash, version);
            if (!PluginFiles.DirectoryPresent(source)) continue;
            // The saved preview establishes ownership even if files were manually removed since confirmation.
            RequireVersionIdentity(item.Id, version, allowMissingManifest: true);
            if (PluginFiles.PathPresent(target)) throw new IOException("历史版本同时出现在安装目录与清理目录，已保留现场：" + source);
            _ = PluginFiles.Files(source).ToArray();
            if (!started) { beforeMove(); started = true; }
            Directory.CreateDirectory(trash);
            Directory.Move(source, target);
        }
        foreach (var version in pending.HistoryVersions!)
            PluginFiles.Delete(trash, PluginFiles.Under(trash, version));
        if (PluginFiles.DirectoryPresent(trash)) Directory.Delete(trash); // Never recursively delete unlisted entries.
    }
}

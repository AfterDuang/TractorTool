using System.Security.Cryptography;
using TractorTool.Core.Packages.Environments;

namespace TractorTool.Core.Storage;

internal static class MigrationFiles
{
    internal static MigrationTarget CopyAndVerify(DataMigrationRequest request, MigrationTarget marker,
        IProgress<string>? progress, CancellationToken token, Func<string, bool>? isRebuilt = null)
    {
        if (!DataDirectories.Exists(request.Source)) throw new DirectoryNotFoundException("原数据目录不可用，未创建空数据替代。");
        bool CopyEntry(MigrationEntry entry) => isRebuilt?.Invoke(entry.Relative) != true;
        var cleanup = Inventory(request.Source, token, includeCache: true);
        var source = Inventory(request.Source, token, skipDownloads: true).Where(CopyEntry).ToList();
        var expected = source.ToDictionary(e => e.Relative, StringComparer.OrdinalIgnoreCase);
        MigrationTarget.ValidateContents(request, allowCache: isRebuilt is not null, allowCopyTemp: true);
        foreach (var entry in Inventory(request.Target, token).Where(CopyEntry))
            if (!expected.TryGetValue(entry.Relative, out var original) || original.IsDirectory != entry.IsDirectory)
                throw new IOException("目标目录含已变化或新增的内容，未覆盖；请选择新的空目录。");
        // Ownership and contents have been checked under the target lease. Reclaim only this
        // transaction's incomplete scratch file before measuring the space needed to retry.
        var temp = Path.Combine(request.Target, MigrationTarget.TempName);
        token.ThrowIfCancellationRequested();
        DataDirectories.CheckPath(temp);
        if (File.Exists(temp)) File.Delete(temp);
        var required = source.Where(e => !e.IsDirectory && !File.Exists(Path.Combine(request.Target, e.Relative))).Sum(e => e.Length);
        var drive = new DriveInfo(Path.GetPathRoot(request.Target)!);
        if (!drive.IsReady || drive.AvailableFreeSpace < required + 16L * 1024 * 1024)
            throw new IOException("目标磁盘可用空间不足，需为数据及迁移记录保留空间。");
        long copied = 0, total = source.Where(e => !e.IsDirectory).Sum(e => e.Length);
        var lastPercent = -1;
        var buffer = new byte[1024 * 1024];
        var copiedEntries = new List<MigrationEntry>(source.Count);
        var hashes = isRebuilt is null ? new Dictionary<string, string>(StringComparer.Ordinal) :
            marker.TargetHashes!.Where(p => isRebuilt(p.Key)).ToDictionary(p => p.Key, p => p.Value, StringComparer.Ordinal);
        foreach (var entry in source)
        {
            token.ThrowIfCancellationRequested();
            var inputPath = Path.Combine(request.Source, entry.Relative);
            var outputPath = Path.Combine(request.Target, entry.Relative);
            DataDirectories.CheckPath(inputPath); DataDirectories.CheckPath(outputPath); DataDirectories.CheckPath(temp);
            if (entry.IsDirectory) { Directory.CreateDirectory(outputPath); copiedEntries.Add(entry); continue; }
            using var input = new FileStream(inputPath, FileMode.Open, FileAccess.Read, FileShare.Read);
            byte[] digest;
            if (File.Exists(outputPath))
            {
                using var existing = new FileStream(outputPath, FileMode.Open, FileAccess.Read, FileShare.Read);
                digest = Hash(input, buffer, token);
                if (input.Length != existing.Length || !digest.AsSpan().SequenceEqual(Hash(existing, buffer, token)))
                    throw new IOException("目标已有不同内容，未覆盖：" + entry.Relative + "。请取消后选择新的空目录。");
                copied += entry.Length;
            }
            else
            {
                using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                using (var output = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None))
                {
                    int count;
                    while ((count = input.Read(buffer)) != 0)
                    {
                        token.ThrowIfCancellationRequested();
                        output.Write(buffer, 0, count); hash.AppendData(buffer, 0, count);
                        copied += count;
                        var percent = total == 0 ? 100 : (int)Math.Min(100, copied * 100d / total);
                        if (percent != lastPercent) { lastPercent = percent; progress?.Report($"正在复制并校验应用数据… {percent}%"); }
                    }
                    output.Flush(true);
                }
                digest = hash.GetHashAndReset();
                using (var verify = File.OpenRead(temp))
                    if (!digest.AsSpan().SequenceEqual(Hash(verify, buffer, token))) throw new IOException("迁移文件校验失败。");
                File.Move(temp, outputPath); // No overwrite, including unexpected target races.
                File.SetLastWriteTimeUtc(outputPath, entry.Modified);
            }
            // FAT/exFAT can round timestamps. Track the target's actual stored value rather
            // than reject an otherwise verified cross-volume copy for timestamp precision.
            copiedEntries.Add(entry with { Modified = File.GetLastWriteTimeUtc(outputPath) });
            hashes.Add(entry.Relative, Convert.ToHexString(digest));
        }
        // The source lease protects cooperating hosts; detect ordinary external changes too.
        if (!source.SequenceEqual(Inventory(request.Source, token, skipDownloads: true).Where(CopyEntry))) throw new IOException("源数据在迁移过程中发生变化，启动指针未切换。");
        if (!cleanup.SequenceEqual(Inventory(request.Source, token, includeCache: true))) throw new IOException("旧数据或缓存在迁移过程中发生变化，启动指针未切换。");
        if (!copiedEntries.SequenceEqual(Inventory(request.Target, token).Where(CopyEntry))) throw new IOException("目标数据在迁移过程中发生变化，启动指针未切换。");
        token.ThrowIfCancellationRequested();
        return marker with { Cleanup = cleanup, TargetHashes = hashes };
    }

    internal static bool RequiresCopy(string relative)
    {
        var parts = relative.Split(Path.DirectorySeparatorChar);
        return parts[0] != "Cache" && !(parts.Length > 1 && parts[0] == "Packages" && parts[1] == ".work");
    }

    internal static void VerifySource(DataMigrationRequest request, string relative,
        IReadOnlyDictionary<string, string> hashes, byte[] buffer, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (!hashes.TryGetValue(relative, out var expected) || !EnvironmentPolicy.IsHash(expected))
            throw new InvalidDataException("迁移缺少原文件摘要：" + relative);
        var path = Path.Combine(request.Source, relative); DataDirectories.CheckPath(path);
        using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (Convert.ToHexString(Hash(file, buffer, token)) != expected)
            throw new IOException("原文件与迁移前摘要不一致，已停止清理：" + relative);
    }

    internal static byte[] Hash(Stream input, byte[] buffer, CancellationToken token)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        int count;
        while ((count = input.Read(buffer)) != 0)
        {
            token.ThrowIfCancellationRequested();
            hash.AppendData(buffer, 0, count);
        }
        return hash.GetHashAndReset();
    }

    internal static List<MigrationEntry> Inventory(string root, CancellationToken token, bool skipDownloads = false, bool includeCache = false) =>
        Inventory(root, includeCache ? DataDirectories.OwnedNames : DataDirectories.PersistentNames, token, skipDownloads);

    internal static List<MigrationEntry> Inventory(string root, string[] folders, CancellationToken token, bool skipDownloads = false)
    {
        var entries = new List<MigrationEntry>();
        foreach (var folder in folders)
        {
            token.ThrowIfCancellationRequested();
            var start = Path.Combine(root, folder); DataDirectories.CheckPath(start);
            if (DataDirectories.Exists(start)) Visit(start);
        }
        return entries.OrderBy(e => e.Relative, StringComparer.Ordinal).ToList();
        void Visit(string path)
        {
            token.ThrowIfCancellationRequested();
            DataDirectories.CheckPath(path);
            var relative = Path.GetRelativePath(root, path);
            if (skipDownloads && relative == Path.Combine("Packages", ".work")) return; // Interrupted downloads are not installed packages.
            var info = new FileInfo(path);
            var directory = (info.Attributes & FileAttributes.Directory) != 0;
            entries.Add(new(relative, directory, directory ? 0 : info.Length, directory ? default : info.LastWriteTimeUtc));
            if (directory) foreach (var child in Directory.EnumerateFileSystemEntries(path)) Visit(child);
        }
    }
}

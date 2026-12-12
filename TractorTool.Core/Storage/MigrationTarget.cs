using System.Text.Json;
using TractorTool.Contracts;
using TractorTool.Core.Packages.Node;
using TractorTool.Core.Packages.Python;

namespace TractorTool.Core.Storage;

internal sealed record MigrationEntry(string Relative, bool IsDirectory, long Length, DateTime Modified);

// Only persisted evidence lives here. The bootstrap record remains the authority for the active root.
internal sealed record MigrationTarget : IVersionedSettings
{
    private const string MarkerName = ".tractortool-migration.json";
    private const string MarkerBackupName = MarkerName + ".bak";
    internal const string TempName = ".tractortool-migration-copy.tmp";

    public int SchemaVersion { get; init; } = 1;
    public DataMigrationRequest? Request { get; init; }
    public string BootstrapRoot { get; init; } = "";
    public List<MigrationEntry>? Cleanup { get; init; }
    public Dictionary<string, string>? TargetHashes { get; init; }
    public List<PythonRebuild>? PythonRebuilds { get; init; }
    public List<NodeRebuild>? NodeRebuilds { get; init; }
    internal bool HasRebuilds => PythonRebuilds is not null || NodeRebuilds is not null;

    // The original source hashes remain in TargetHashes. Generated target
    // files have their own inventory; they are never represented as byte-for-byte copies.
    internal sealed record PythonRebuild(PythonMigrationEnvironment Environment,
        List<MigrationEntry>? TargetEntries, Dictionary<string, string>? TargetHashes);

    internal sealed record NodeRebuild(NodeMigrationEnvironment Environment,
        List<MigrationEntry>? TargetEntries, Dictionary<string, string>? TargetHashes);

    internal static string? ContentIssue(string target, string? ownedPending = null)
    {
        DataDirectories.CheckPath(target);
        if (File.Exists(target) || (Directory.Exists(target) && Directory.EnumerateFileSystemEntries(target)
            .Any(p => Path.GetFileName(p) != "host.lock" && Path.GetFileName(p) != ownedPending)))
            return "请选择空目录；不会合并或覆盖目标中的已有数据。";
        return null;
    }

    internal static void CheckBeforeLease(DataMigrationRequest request)
    {
        if (!File.Exists(Path.Combine(request.Target, MarkerName)) && ContentIssue(request.Target, MarkerPendingName(request)) is { } occupied)
            throw new InvalidDataException(occupied);
    }

    internal static MigrationTarget Open(DataMigrationRequest request, string bootstrapRoot, bool create)
    {
        var markerPath = Path.Combine(request.Target, MarkerName);
        DataDirectories.CheckPath(markerPath);
        var marker = new JsonFileStore<MigrationTarget>(markerPath);
        if (!File.Exists(markerPath))
        {
            if (!create) throw new InvalidDataException("迁移目标归属标记缺失。");
            if (ContentIssue(request.Target, MarkerPendingName(request)) is { } occupied) throw new InvalidDataException(occupied);
            new MigrationTarget { Request = request with { Error = null }, BootstrapRoot = bootstrapRoot }.Save(request);
        }
        var saved = marker.Load();
        if (saved.Request != (request with { Error = null }) || !DataDirectories.Same(saved.BootstrapRoot, bootstrapRoot))
            throw new InvalidDataException("目标属于其他迁移记录，原内容保留。");
        return saved;
    }

    internal static void ValidateContents(DataMigrationRequest request, bool allowCache, bool allowCopyTemp)
    {
        var folders = allowCache ? DataDirectories.OwnedNames : DataDirectories.PersistentNames;
        foreach (var entry in Directory.EnumerateFileSystemEntries(request.Target))
        {
            DataDirectories.CheckPath(entry);
            var name = Path.GetFileName(entry);
            if (folders.Contains(name, StringComparer.Ordinal) || name is MarkerName or MarkerBackupName or "host.lock" ||
                name == MarkerPendingName(request) || allowCopyTemp && name == TempName) continue;
            throw new IOException(allowCopyTemp
                ? "目标目录出现不属于此次迁移的内容，请选择新的空目录。"
                : "迁移目标出现不属于此次迁移的根目录内容，原数据已保留。");
        }
    }

    internal void Save(DataMigrationRequest request)
    {
        var path = Path.Combine(request.Target, MarkerName);
        var pending = Path.Combine(request.Target, MarkerPendingName(request));
        DataDirectories.CheckPath(path); DataDirectories.CheckPath(path + ".bak"); DataDirectories.CheckPath(pending);
        // This filename belongs to the persisted bootstrap request. A crash during a
        // marker write can be retried without accepting arbitrary root-level temp files.
        using (var stream = new FileStream(pending, FileMode.Create, FileAccess.Write, FileShare.None))
        {
            JsonSerializer.Serialize(stream, this, JsonOptions.Value);
            stream.Flush(true);
        }
        if (File.Exists(path)) File.Replace(pending, path, path + ".bak");
        else File.Move(pending, path);
    }

    private static string MarkerPendingName(DataMigrationRequest request) => MarkerName + "." + request.Id + ".tmp";
}

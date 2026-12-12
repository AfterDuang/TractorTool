using TractorTool.Contracts;
using TractorTool.Contracts.Packages;
using TractorTool.Core.Packages.Python;
using TractorTool.Core.Packages.Node;
using TractorTool.Core.Storage;

namespace TractorTool.Core.Packages;

internal sealed class PackageStorage(string root, string rid, IAppLog log)
{
    private const string WorkMarker = "TractorTool.PackageWork.v1";
    private const string RepairMarker = "TractorTool.PackageRepair.v1";
    private const string NativeRootMarker = ".native-packages";
    private const string NativeRootIdentity = "TractorTool.NativePackages.v1";
    private readonly object _gate = new();
    private readonly HashSet<PackageReference> _ambiguousInstallations = [];
    private readonly Dictionary<PackageReference, string> _installedLocations = [];

    internal string Error { get; private set; } = "";

    internal bool IsAmbiguous(PackageReference key)
    {
        lock (_gate) return _ambiguousInstallations.Contains(key);
    }

    internal void RegisterLocation(PackageReference key, string directory, string? knownDirectory)
    {
        lock (_gate)
        {
            var previousDirectory = _installedLocations.GetValueOrDefault(key) ?? knownDirectory;
            if (previousDirectory is not null && !string.Equals(previousDirectory, directory,
                OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal))
            {
                _ambiguousInstallations.Add(key);
                throw new InvalidDataException("同一依赖存在多种安装目录，已保留文件，不能复用或清理。");
            }
            _installedLocations[key] = directory;
        }
    }

    internal string ToolDirectory(PackageReference key) =>
        PackageFiles.SafePath(root, $"{key.Id}/{key.Version}/{rid}");

    internal string PackageDirectory(PackageDefinition definition)
    {
        lock (_gate) return ResolveDirectory(definition);
    }

    private string ResolveDirectory(PackageDefinition definition)
    {
        var parent = root;
        if (definition.Kind == PackageKind.NativeLibrary)
        {
            parent = PackageFiles.SafePath(root, "DLL");
            if (HasDirectory(parent) && !IsNativeRoot(parent) && Directory.EnumerateFileSystemEntries(parent).Any())
                throw new InvalidDataException("Packages/DLL 已被旧依赖或未知文件占用，已保留文件，不能作为运行库目录。");
        }
        else if (string.Equals(definition.Package.Id, "DLL", StringComparison.OrdinalIgnoreCase) &&
            IsNativeRoot(PackageFiles.SafePath(root, "DLL")))
            throw new InvalidDataException("依赖标识 DLL 与运行库分类目录冲突，请使用独立标识。");
        else if (definition.Kind == PackageKind.Tool && string.Equals(definition.Package.Id, "uv", StringComparison.OrdinalIgnoreCase) &&
            PythonEnvironmentService.IsOwnedRoot(PackageFiles.SafePath(root, "uv")))
            throw new InvalidDataException("依赖标识 uv 与 Python 环境分类目录冲突，请使用独立标识。");
        else if (definition.Kind == PackageKind.Tool && string.Equals(definition.Package.Id, "Node", StringComparison.OrdinalIgnoreCase) &&
            NodeEnvironmentService.IsOwnedRoot(PackageFiles.SafePath(root, "Node")))
            throw new InvalidDataException("依赖标识 Node 与 Node 环境分类目录冲突，请使用独立标识。");
        var directory = PackageFiles.SafePath(parent, $"{definition.Package.Id}/{definition.Package.Version}/{definition.Rid}");
        if (_installedLocations.TryGetValue(definition.Package, out var existing) && !string.Equals(existing, directory,
            OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal))
            throw new InvalidDataException("该依赖版本已存在于另一安装目录，已保留文件，不能以不同类型重新安装。");
        return directory;
    }

    // An explicit marker distinguishes the category from an existing package literally named DLL.
    // Only an absent/empty directory may be claimed; unknown contents are never moved or deleted.
    private static bool IsNativeRoot(string directory)
    {
        var marker = PackageFiles.SafePath(directory, NativeRootMarker);
        var info = new FileInfo(marker);
        if (!info.Exists) return false;
        if (info.Length != NativeRootIdentity.Length || File.ReadAllText(marker) != NativeRootIdentity)
            throw new InvalidDataException("DLL 运行库目录标记无效，已保留文件。");
        return true;
    }

    internal void PreparePackageParent(PackageDefinition definition, string work)
    {
        // Legacy tools named uv or Node also compete with the language environment's root claim.
        var id = definition.Package.Id;
        var category = id.Equals("uv", StringComparison.OrdinalIgnoreCase) ? "uv" :
            id.Equals("Node", StringComparison.OrdinalIgnoreCase) ? "Node" : null;
        if (definition.Kind == PackageKind.Tool && category is not null)
        {
            lock (FileLocks.For(Path.Combine(root, category))) CreateParent(definition, work);
        }
        else CreateParent(definition, work);
    }

    private void CreateParent(PackageDefinition definition, string work)
    {
        lock (_gate)
        {
            var directory = ResolveDirectory(definition);
            if (definition.Kind == PackageKind.NativeLibrary)
            {
                var parent = PackageFiles.SafePath(root, "DLL");
                if (!IsNativeRoot(parent))
                {
                    Directory.CreateDirectory(parent);
                    var marker = PackageFiles.SafePath(work, NativeRootMarker);
                    File.WriteAllText(marker, NativeRootIdentity);
                    File.Move(marker, PackageFiles.SafePath(parent, NativeRootMarker));
                }
            }
            Directory.CreateDirectory(Path.GetDirectoryName(directory)!);
        }
    }

    internal IReadOnlyList<(PackageReference Key, string Directory, PackageKind Kind)> Discover()
    {
        var locations = new List<(PackageReference, string, PackageKind)>();
        // The marker adds exactly one owned level for native packages. Legacy DLL/<version>
        // remains a tool package; unknown files are never recursively adopted or deleted.
        try
        {
            if (!Directory.Exists(root)) return locations;
            foreach (var id in ReadDirectories(root).Where(p => !Path.GetFileName(p).StartsWith('.')))
            {
                try
                {
                    if (string.Equals(Path.GetFileName(id), "uv", StringComparison.OrdinalIgnoreCase) &&
                        PythonEnvironmentService.IsOwnedRoot(id)) continue;
                    if (string.Equals(Path.GetFileName(id), "Node", StringComparison.OrdinalIgnoreCase) &&
                        NodeEnvironmentService.IsOwnedRoot(id)) continue;
                    if (string.Equals(Path.GetFileName(id), "DLL", StringComparison.OrdinalIgnoreCase) && IsNativeRoot(id))
                    {
                        foreach (var nativeId in ReadDirectories(id).Where(p => !Path.GetFileName(p).StartsWith('.')))
                            AddVersions(nativeId, PackageKind.NativeLibrary);
                    }
                    else AddVersions(id, PackageKind.Tool);
                }
                catch (Exception ex)
                {
                    Error = "部分依赖目录不可读取，已保留文件：" + ex.Message;
                    log.Write(AppLogLevel.Warning, "Packages", Error, ex);
                }
            }
        }
        catch (Exception ex) { Error = "读取依赖安装目录失败：" + ex.Message; log.Write("Packages", Error, ex); }
        return locations;

        void AddVersions(string id, PackageKind kind)
        {
            foreach (var version in ReadDirectories(id).Where(p => !Path.GetFileName(p).StartsWith('.')))
            {
                var key = new PackageReference(Path.GetFileName(id), Path.GetFileName(version));
                locations.Add((key, Path.Combine(version, rid), kind));
            }
        }
    }

    private string[] ReadDirectories(string path)
    {
        try { PackageFiles.CheckPath(path); return Directory.GetDirectories(path); }
        catch (Exception ex)
        {
            Error = "部分依赖目录不可读取，已保留文件：" + ex.Message;
            log.Write("Packages", Error, ex); return [];
        }
    }

    internal void UpgradeReceipt(string directory, PackageReceipt receipt, PackageDefinition definition)
    {
        try { receipt.Upgrade(directory, definition); }
        catch (Exception ex)
        {
            // A failed metadata upgrade must not disable a valid v1 installation.
            Error = "旧安装记录暂未升级，工具仍可使用：" + ex.Message;
            log.Write("Packages", Error, ex);
        }
    }

    internal void Commit(string work, string staging, string directory, bool replace)
    {
        if (replace && HasDirectory(directory)) ReplacePackage(work, staging, directory);
        else Directory.Move(staging, directory);
    }

    private static string ReplacementDirectory(string directory) =>
        PackageFiles.SafePath(Path.GetDirectoryName(directory)!, ".repair-" + Path.GetFileName(directory));

    private void ReplacePackage(string work, string staging, string directory)
    {
        // Publish a complete transaction before moving the installed directory. Ordinary
        // .work cleanup can then never discard the only copy of the previous installation.
        var prepared = Path.Combine(work, "replacement");
        Directory.CreateDirectory(prepared);
        File.WriteAllText(Path.Combine(prepared, "owner.txt"), RepairMarker);
        Directory.Move(staging, Path.Combine(prepared, "incoming"));
        var transaction = ReplacementDirectory(directory);
        Directory.Move(prepared, transaction);
        try
        {
            Directory.Move(directory, Path.Combine(transaction, "previous"));
            Directory.Move(Path.Combine(transaction, "incoming"), directory);
        }
        catch
        {
            RecoverReplacement(directory, work);
            throw;
        }
        try { RetireReplacement(transaction, work); }
        catch (Exception ex) { log.Write(AppLogLevel.Warning, "Packages", "新安装已就绪，旧目录将在下次启动时清理。", ex); }
    }

    internal bool RecoverReplacement(string directory, string? work = null)
    {
        var transaction = ReplacementDirectory(directory);
        if (!HasDirectory(transaction)) return false;
        if (NativePackageRetention.IsRetained(directory))
            throw new InvalidOperationException("运行库已为当前进程保留，请退出软件后再恢复安装。");
        var marker = new FileInfo(PackageFiles.SafePath(transaction, "owner.txt"));
        if (!marker.Exists || marker.Length != RepairMarker.Length || File.ReadAllText(marker.FullName) != RepairMarker)
            throw new InvalidDataException("修复暂存目录身份不明，已保留原文件。");
        var previous = PackageFiles.SafePath(transaction, "previous");
        if (HasDirectory(previous))
        {
            if (!HasDirectory(directory))
                Directory.Move(previous, directory); // Interrupted between renames. Restore before reading the receipt.
            else if (HasDirectory(PackageFiles.SafePath(transaction, "incoming")))
                throw new IOException("修复目标被其他文件占用，已保留原安装与替代包。");
        }
        // Keep the startup sweep from seeing a new work directory before the journal is inside it.
        lock (_gate) RetireReplacement(transaction, work ?? NewWorkDirectory());
        return true;
    }

    internal static bool HasDirectory(string directory)
    {
        PackageFiles.CheckPath(directory);
        var attributes = new FileInfo(directory).Attributes;
        if (attributes == (FileAttributes)(-1)) return false;
        if (!attributes.HasFlag(FileAttributes.Directory)) throw new IOException("工具目录被文件占用：" + directory);
        return true;
    }

    private static void RetireReplacement(string transaction, string work) =>
        Directory.Move(transaction, Path.Combine(work, Guid.NewGuid().ToString("N")));

    internal string NewWorkDirectory()
    {
        var work = PackageFiles.SafePath(root, ".work/" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(work);
        File.WriteAllText(Path.Combine(work, "owner.txt"), WorkMarker);
        return work;
    }

    internal void RecoverWork()
    {
        try
        {
            var parent = PackageFiles.SafePath(root, ".work");
            if (!Directory.Exists(parent)) return;
            // Request-side journal recovery can retire more directories while this scan is running.
            string[] candidates;
            lock (_gate) candidates = Directory.GetDirectories(parent);
            foreach (var work in candidates)
            {
                if (!Guid.TryParseExact(Path.GetFileName(work), "N", out _)) continue;
                try
                {
                    var marker = PackageFiles.SafePath(work, "owner.txt");
                    if (File.Exists(marker) && new FileInfo(marker).Length == WorkMarker.Length && File.ReadAllText(marker) == WorkMarker)
                        DeleteWork(work);
                }
                catch (Exception ex) { log.Write("Packages", "保留无法恢复的工具暂存目录：" + work, ex); }
            }
        }
        catch (Exception ex) { log.Write("Packages", "检查工具暂存目录失败", ex); }
    }

    internal void DeleteWork(string work) => PackageFiles.DeleteOwnedTree(root, work, "owner.txt");

    internal void Cleanup(string work)
    {
        try { DeleteWork(work); }
        catch (Exception ex) { log.Write("Packages", "工具临时目录清理失败，保留供排查：" + work, ex); }
    }
}

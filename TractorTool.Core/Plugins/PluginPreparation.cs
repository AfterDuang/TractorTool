using TractorTool.Contracts;
using TractorTool.Core.Packages.Node;
using TractorTool.Core.Packages.Python;
using TractorTool.Core.Storage;

namespace TractorTool.Core.Plugins;

// Disk work only. The plugin instance and its UI registrations stay on the loading context.
internal sealed record PluginPreparation(Type EntryType, string DataDirectory,
    PythonEnvironmentDefinition[] Python, NodeEnvironmentDefinition[] Node)
{
    internal static PluginPreparation Read(PluginRecord record, AppPaths paths, string rid)
    {
        var manifest = record.Manifest!;
        var path = ManifestValidator.EntryPath(manifest, record.Directory);
        if (!File.Exists(path)) throw new FileNotFoundException("找不到入口程序集", path);
        foreach (var file in PluginFiles.Files(record.Directory))
            PluginAssemblyPolicy.ValidatePluginFile(file, manifest);
        var assembly = new PluginLoadContext(path, record.Directory).LoadFromAssemblyPath(path);
        if (assembly.GetReferencedAssemblies().Any(a => PluginAssemblyPolicy.IsHostInternal(a.Name)))
            throw new InvalidDataException("插件引用了宿主或 Core；只允许依赖公开 Contracts/UI SDK。");
        var type = assembly.GetType(manifest.EntryType, throwOnError: true)!;
        if (!typeof(IPlugin).IsAssignableFrom(type) || type.IsAbstract) throw new InvalidDataException("入口类型必须实现 IPlugin。");
        var python = manifest.PythonEnvironments.Select(d => PythonEnvironmentDefinitions.Snapshot(
            d, manifest.Id, manifest.Version, manifest.Name, record.Directory, rid)).ToArray();
        var node = manifest.NodeEnvironments.Select(d => NodeEnvironmentDefinitions.Snapshot(
            d, manifest.Id, manifest.Version, manifest.Name, record.Directory, rid)).ToArray();
        var data = paths.GetPluginDataDirectory(manifest.Id);
        Directory.CreateDirectory(data);
        return new(type, data, python, node);
    }
}

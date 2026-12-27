using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using TractorTool.Contracts;
using TractorTool.Contracts.Packages;
using TractorTool.Core.Storage;
using TractorTool.Core.Packages;
using TractorTool.Core.Packages.Python;
using TractorTool.Core.Packages.Node;

namespace TractorTool.Core.Plugins;

public sealed record PluginManifest
{
    public int SchemaVersion { get; init; }
    public string Id { get; init; } = "";
    public string Name { get; init; } = "";
    public string Version { get; init; } = "";
    public string EntryAssembly { get; init; } = "";
    public string EntryType { get; init; } = "";
    public string ApiVersion { get; init; } = "";
    public string UiApiVersion { get; init; } = "";
    public string AvaloniaVersion { get; init; } = "";
    public string[] SupportedPlatforms { get; init; } = [];
    public PluginDependency[] Dependencies { get; init; } = [];
    public PythonEnvironmentDeclaration[] PythonEnvironments { get; init; } = [];
    public NodeEnvironmentDeclaration[] NodeEnvironments { get; init; } = [];
    public string Description { get; init; } = "";
    public string Author { get; init; } = "";

    internal (PythonEnvironmentDefinition[] Python, NodeEnvironmentDefinition[] Node) ReadEnvironments(string directory, string rid) =>
        (PythonEnvironments.Select(d => PythonEnvironmentDefinitions.Snapshot(d, Id, Version, Name, directory, rid)).ToArray(),
         NodeEnvironments.Select(d => NodeEnvironmentDefinitions.Snapshot(d, Id, Version, Name, directory, rid)).ToArray());
}

public sealed record HostCompatibility(string Platform, string Rid, string UiApiVersion, string AvaloniaVersion)
{
    private const int PackageMinor = 2;
    private const int NativeLibraryMinor = 8;
    private const int PythonMinor = 9;
    private const int NodeMinor = 10;
    private const int NativeArchiveMinor = 11;

    // Manifest versions are canonical major.minor pairs, not decimal numbers or arbitrary System.Version strings.
    private static int SupportedMinor(string requested, string current) =>
        Version.TryParse(requested, out var version) && version.Build == -1 && version.ToString() == requested &&
        Version.TryParse(current, out var maximum) && maximum.Build == -1 && maximum.ToString() == current &&
        version.Major == maximum.Major && version <= maximum ? version.Minor : -1;

    internal static bool SupportsNativeLibraries(string apiVersion) =>
        SupportedMinor(apiVersion, PluginApi.Version) >= NativeLibraryMinor;

    public string? Check(PluginManifest manifest)
    {
        var api = SupportedMinor(manifest.ApiVersion, PluginApi.Version);
        if (api < 0 || SupportedMinor(manifest.UiApiVersion, UiApiVersion) < 0)
            return $"协议不兼容：需要 API {manifest.ApiVersion} / UI {manifest.UiApiVersion}，宿主为 {PluginApi.Version} / {UiApiVersion}";
        if (manifest.AvaloniaVersion != AvaloniaVersion)
            return $"Avalonia 版本不兼容：插件 {manifest.AvaloniaVersion}，宿主 {AvaloniaVersion}";
        if (!manifest.SupportedPlatforms.Contains(Platform, StringComparer.OrdinalIgnoreCase) &&
            !manifest.SupportedPlatforms.Contains(Rid, StringComparer.OrdinalIgnoreCase))
            return $"不支持当前平台 {Rid}";
        return CheckDeclaredFeatures(manifest, api, allowLegacyReferences: false);
    }

    // Old id/version references remain readable for discovery. New declarations carry their own API requirements.
    internal static string? CheckDeclaredFeatures(PluginManifest manifest) =>
        CheckDeclaredFeatures(manifest, SupportedMinor(manifest.ApiVersion, PluginApi.Version), allowLegacyReferences: true);

    private static string? CheckDeclaredFeatures(PluginManifest manifest, int api, bool allowLegacyReferences)
    {
        if (api < PackageMinor && manifest.Dependencies.Any(d => !allowLegacyReferences || d.Downloads.Length != 0))
            return $"使用外部工具必须声明 API 1.{PackageMinor} 或更高。";
        if (api < NativeLibraryMinor && manifest.Dependencies.Any(d => d.Downloads.Any(p => p.Kind == PackageKind.NativeLibrary)))
            return $"使用原生运行库必须声明 API 1.{NativeLibraryMinor} 或更高。";
        if (api < NativeArchiveMinor && manifest.Dependencies.Any(d => d.Downloads.Any(p => p.Archives.Count != 0)))
            return $"使用原生归档组合必须声明 API 1.{NativeArchiveMinor} 或更高。";
        if (api < PythonMinor && manifest.PythonEnvironments.Length != 0)
            return $"使用 Python 环境必须声明 API 1.{PythonMinor} 或更高。";
        if (api < NodeMinor && manifest.NodeEnvironments.Length != 0)
            return $"使用 Node 环境必须声明 API 1.{NodeMinor} 或更高。";
        return null;
    }
}

public static class ManifestValidator
{
    private static readonly JsonSerializerOptions Json = new(JsonOptions.Value) { AllowDuplicateProperties = false };
    private static readonly UTF8Encoding Utf8 = new(encoderShouldEmitUTF8Identifier: true, throwOnInvalidBytes: true);

    // Bound the decompressed bytes before decoding. Recognize BOMs from older manifests.
    internal static PluginManifest Deserialize(Stream input, long length)
    {
        if (length > 128 * 1024) throw new InvalidDataException("插件清单超过 128 KiB。");
        var bytes = new byte[(int)length];
        input.ReadExactly(bytes);
        if (input.ReadByte() != -1) throw new InvalidDataException("插件清单大小与声明不一致。");
        using var reader = new StreamReader(new MemoryStream(bytes), Utf8, detectEncodingFromByteOrderMarks: true);
        try
        {
            return JsonSerializer.Deserialize<PluginManifest>(reader.ReadToEnd(), Json)
                ?? throw new InvalidDataException("插件清单为空。");
        }
        catch (DecoderFallbackException ex) { throw new JsonException("插件清单编码无效。", ex); }
    }

    public static PluginManifest Read(string directory)
    {
        var manifest = ReadDeclaration(directory);
        _ = manifest.ReadEnvironments(directory, "win-x64");
        return manifest;
    }

    // Reference publication consumes the validated environment snapshots itself.
    internal static PluginManifest ReadDeclaration(string directory)
    {
        var path = Path.Combine(directory, "plugin.json");
        CheckNoLinks(directory);
        CheckNoLinks(path);
        using var input = File.OpenRead(path);
        var manifest = Deserialize(input, input.Length);
        Validate(manifest, directory);
        return manifest;
    }

    public static void Validate(PluginManifest m, string directory)
    {
        if (m.SchemaVersion != 1) throw new InvalidDataException("不支持的清单 schemaVersion。");
        AppPaths.ValidateId(m.Id);
        if (string.IsNullOrWhiteSpace(m.Name) || string.IsNullOrWhiteSpace(m.EntryType))
            throw new InvalidDataException("清单缺少名称或入口类型。");
        ValidateVersion(m.Version);
        var info = new DirectoryInfo(directory);
        if (!string.Equals(info.Name, m.Version, StringComparison.Ordinal) ||
            !string.Equals(info.Parent?.Name, m.Id, StringComparison.Ordinal))
            throw new InvalidDataException("清单 id/version 与 Plugins/<PluginId>/<Version> 目录不一致。");
        if (string.IsNullOrWhiteSpace(m.ApiVersion) || string.IsNullOrWhiteSpace(m.UiApiVersion) || string.IsNullOrWhiteSpace(m.AvaloniaVersion))
            throw new InvalidDataException("清单缺少 SDK 版本声明。");
        if (m.SupportedPlatforms is null || m.SupportedPlatforms.Length == 0 || m.SupportedPlatforms.Any(string.IsNullOrWhiteSpace) || m.Dependencies is null)
            throw new InvalidDataException("清单平台或依赖列表无效。");
        if (m.Dependencies.Length > 32 || m.Dependencies.Select(d => d?.Package).Distinct().Count() != m.Dependencies.Length)
            throw new InvalidDataException("清单依赖过多或重复。");
        foreach (var dependency in m.Dependencies)
        {
            if (dependency is null) throw new InvalidDataException("清单依赖不能为空。");
            AppPaths.ValidateId(dependency.Id); ValidateVersion(dependency.Version);
            if (dependency.Downloads is null || dependency.Downloads.Length > 16 ||
                dependency.Downloads.Select(d => d?.Rid).Distinct(StringComparer.OrdinalIgnoreCase).Count() != dependency.Downloads.Length)
                throw new InvalidDataException("依赖下载平台无效或重复。");
            foreach (var download in dependency.Downloads)
                _ = (download ?? throw new InvalidDataException("依赖下载资料为空。")).Definition(dependency.Package);
            if (dependency.Downloads.Select(d => d.Kind).Distinct().Count() > 1)
                throw new InvalidDataException("同一依赖在不同平台必须声明相同的包类型。");
        }
        if (m.PythonEnvironments is null || m.PythonEnvironments.Length > 8 ||
            m.PythonEnvironments.Any(p => p is null) ||
            m.PythonEnvironments.Select(p => p.Id).Distinct(StringComparer.OrdinalIgnoreCase).Count() != m.PythonEnvironments.Length)
            throw new InvalidDataException("Python 环境声明无效、过多或重复。");
        if (m.NodeEnvironments is null || m.NodeEnvironments.Length > 8 ||
            m.NodeEnvironments.Any(p => p is null) ||
            m.NodeEnvironments.Select(p => p.Id).Distinct(StringComparer.OrdinalIgnoreCase).Count() != m.NodeEnvironments.Length)
            throw new InvalidDataException("Node 环境声明无效、过多或重复。");
        if (HostCompatibility.CheckDeclaredFeatures(m) is { } error) throw new InvalidDataException(error);
        foreach (var environment in m.PythonEnvironments) PythonEnvironmentDefinitions.ValidateDeclaration(environment);
        foreach (var environment in m.NodeEnvironments) NodeEnvironmentDefinitions.ValidateDeclaration(environment);
        _ = EntryPath(m, directory);
    }

    public static void ValidateVersion(string value)
    {
        if (!Regex.IsMatch(value ?? "", @"^(0|[1-9]\d*)\.(0|[1-9]\d*)\.(0|[1-9]\d*)$") || !Version.TryParse(value, out _))
            throw new InvalidDataException("插件版本须为三段数字版本。");
    }

    public static string EntryPath(PluginManifest m, string directory)
    {
        var entry = m.EntryAssembly;
        if (string.IsNullOrWhiteSpace(entry) || Path.IsPathRooted(entry) || entry.Contains(':') ||
            entry.Split('/', '\\').Any(part => part is ".." or "." or "") ||
            !entry.EndsWith(".dll", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("入口程序集必须为包内 DLL 相对路径。");
        return PackagePath(directory, Path.GetFullPath(Path.Combine(directory, entry)));
    }

    // Entry assemblies and private managed/native dependencies obey the same package boundary.
    public static string PackagePath(string directory, string path)
    {
        directory = AppPaths.Absolute(directory);
        path = AppPaths.Absolute(path);
        if (!AppPaths.Contains(directory, path)) throw new InvalidDataException("插件程序集路径越界。");
        // Missing DLL is a load failure; links are rejected before code can execute.
        for (var current = path; ; current = Path.GetDirectoryName(current)!)
        {
            CheckNoLinks(current);
            if (string.Equals(current, directory, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal)) break;
        }
        return path;
    }

    public static void CheckNoLinks(string path)
    {
        if ((File.Exists(path) || Directory.Exists(path)) && (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
            throw new InvalidDataException($"插件目录不接受链接或重解析点：{path}");
    }
}

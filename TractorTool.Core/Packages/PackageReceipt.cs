using System.Text.Json;
using TractorTool.Contracts.Packages;

namespace TractorTool.Core.Packages;

internal sealed record PackageReceipt(int Schema, string ArchiveHash, Dictionary<string, string> Tools, long InstalledBytes,
    PackageDefinition? Definition = null, string? ManifestHash = null)
{
    internal static Task WriteAsync(string staging, PackageDefinition definition, Dictionary<string, string> hashes,
        long installedBytes, string? manifestHash, CancellationToken token)
    {
        var schema = manifestHash is null ? 2 : definition.Archives.Count == 0 ? 3 : 4;
        var receipt = new PackageReceipt(schema, definition.Sha256, hashes, installedBytes, definition, manifestHash);
        return File.WriteAllTextAsync(Path.Combine(staging, "receipt.json"), JsonSerializer.Serialize(receipt), token);
    }

    internal static PackageReceipt Read(string directory)
    {
        var path = PackageFiles.SafePath(directory, "receipt.json");
        if (!IsRegularFile(path) || new FileInfo(path).Length > 65536) throw new InvalidDataException("工具安装记录缺失或过大。");
        return JsonSerializer.Deserialize<PackageReceipt>(File.ReadAllText(path))
            ?? throw new InvalidDataException("安装记录为空。");
    }

    // A damaged payload can still belong to the host. Check ownership separately from readiness.
    internal void ValidateIdentity(PackageDefinition expected)
    {
        if (Schema is not (1 or 2 or 3 or 4) || !string.Equals(ArchiveHash, expected.Sha256, StringComparison.OrdinalIgnoreCase) ||
            Tools is null || Tools.Count != expected.Tools.Count || InstalledBytes <= 0 || InstalledBytes > 1024L * 1024 * 1024)
            throw new InvalidDataException("工具安装记录与目录不符。");
        if ((expected.Kind == PackageKind.NativeLibrary) != (Schema is 3 or 4) ||
            (expected.Archives.Count != 0) != (Schema == 4))
            throw new InvalidDataException("依赖类型与安装记录版本不符。");
        if (Schema >= 2)
        {
            var definition = Definition ?? throw new InvalidDataException("安装记录缺少工具资料。");
            PackageDefinitions.Validate(definition);
            PackageDefinitions.RequireSameArtifact(expected, definition);
        }
        if (Schema is 3 or 4 && (ManifestHash is not { Length: 64 } || !ManifestHash.All(Uri.IsHexDigit)))
            throw new InvalidDataException("运行库安装记录缺少有效的载荷摘要，无法确认目录归属。");
    }

    internal void ValidatePayloadMetadata(string directory, PackageDefinition expected)
    {
        foreach (var (name, tool) in expected.Tools)
            if (!Tools.TryGetValue(name, out var hash) || hash is null || hash.Length != 64 || !hash.All(Uri.IsHexDigit) ||
                !IsRegularFile(PackageFiles.SafePath(directory, tool.Path))) throw new InvalidDataException("工具文件缺失或安装记录无效。");
        if (Schema is 3 or 4)
            NativePackageIntegrity.ValidateReceiptMetadata(directory, ManifestHash!);
    }

    internal async Task VerifyContentAsync(string directory, PackageDefinition expected, CancellationToken token)
    {
        foreach (var (name, tool) in expected.Tools)
        {
            token.ThrowIfCancellationRequested();
            var path = PackageFiles.SafePath(directory, tool.Path);
            var hash = await PackageFiles.HashAsync(path, token).ConfigureAwait(false);
            if (!string.Equals(hash, Tools[name], StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("工具文件校验失败，请在外部依赖设置中重新安装。");
        }
        if (expected.Kind == PackageKind.NativeLibrary)
            await NativePackageIntegrity.ValidateAsync(directory, expected, ManifestHash!, token).ConfigureAwait(false);
    }

    internal void Upgrade(string directory, PackageDefinition definition)
    {
        var path = PackageFiles.SafePath(directory, "receipt.json");
        var temporary = PackageFiles.SafePath(directory, "receipt-" + Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            File.WriteAllText(temporary, JsonSerializer.Serialize(this with { Schema = 2, Definition = definition }));
            File.Move(temporary, path, true);
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }

    private static bool IsRegularFile(string path)
    {
        // Exists hides access errors; preserve them so an unreadable file is not classified as missing.
        var attributes = new FileInfo(path).Attributes;
        return attributes != (FileAttributes)(-1) && (attributes & (FileAttributes.Directory | FileAttributes.ReparsePoint)) == 0;
    }
}

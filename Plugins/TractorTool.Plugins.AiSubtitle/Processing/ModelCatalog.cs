using System.Security.Cryptography;
using System.Text.Json;

namespace TractorTool.Plugins.AiSubtitle.Processing;

internal sealed record ModelCatalog(LocalModel Recognition, LocalModel Translation)
{
    internal static string PluginDirectory { get; } = Path.GetDirectoryName(typeof(AiSubtitlePlugin).Assembly.Location)!;

    internal static async Task<ModelCatalog> LoadAsync(CancellationToken token)
    {
        await using var stream = File.OpenRead(Path.Combine(PluginDirectory, "Models.json"));
        return await JsonSerializer.DeserializeAsync<ModelCatalog>(stream, JsonSerializerOptions.Web, token)
            ?? throw new InvalidDataException("缺少 AI 字幕模型清单，请重新安装插件。");
    }
}

internal sealed record ModelSelection(LocalModel Model, string Location)
{
    internal void Verify(IProgress<JobProgress> progress, CancellationToken token)
    {
        if (!Path.IsPathFullyQualified(Location))
            throw new InvalidDataException("请在「设置 → 插件设置 → AI 字幕」中选择本地模型。");
        if (!Path.GetFileName(Location).Equals(Model.File.Name, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException($"请选择 {Model.File.Name}。");
        Model.File.Verify(Location, progress, token);
    }
}

internal sealed record LocalModel(string Repository, string Revision, string License, Uri LicenseUrl, ModelFile File)
{
    public Uri Source => new($"https://huggingface.co/{Repository}/tree/{Revision}");
    public string VersionLabel => $"Hugging Face · {Repository} · {Revision[..12]}";
    public string Size => ModelProgress.FormatSize(File.Size);
}

internal sealed record ModelFile(string Name, long Size, string Sha256)
{
    // A verified file can be reused within this session until its path, size or modification time changes.
    private sealed record VerifiedFile(string Path, DateTime Modified);
    private volatile VerifiedFile? _verified;

    internal void Verify(string path, IProgress<JobProgress> progress, CancellationToken token, string? publishTo = null)
    {
        token.ThrowIfCancellationRequested();
        var info = new FileInfo(path);
        if (!info.Exists) throw new InvalidDataException($"找不到 {Name}，请检查模型位置或补齐文件。");
        if (info.Length != Size) throw new InvalidDataException($"{Name} 大小不符，请确认版本或更换保存位置。");
        var modified = info.LastWriteTimeUtc;
        if (_verified is { } previous && previous.Path == info.FullName && previous.Modified == modified) return;

        var report = ModelProgress.Track("正在校验", this, progress);
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        using (var input = info.OpenRead())
        {
            var buffer = new byte[1024 * 1024];
            report(0);
            int count;
            while ((count = input.Read(buffer)) > 0)
            {
                token.ThrowIfCancellationRequested();
                hash.AppendData(buffer, 0, count);
                report(input.Position);
            }
        }
        token.ThrowIfCancellationRequested();
        if (!Convert.ToHexString(hash.GetHashAndReset()).Equals(Sha256, StringComparison.OrdinalIgnoreCase))
        {
            if (publishTo is null)
                throw new InvalidDataException($"{Name} 校验失败。已保留原文件，请检查版本或换一个目录下载。");
            info.Delete();
            throw new InvalidDataException($"{Name} 校验失败，已移除损坏的下载片段。请重新下载。");
        }
        if (publishTo is not null) info.MoveTo(publishTo);
        _verified = new(info.FullName, modified);
    }
}

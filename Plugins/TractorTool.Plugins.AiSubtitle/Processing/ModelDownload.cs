using System.Diagnostics;
using TractorTool.Contracts;

namespace TractorTool.Plugins.AiSubtitle.Processing;

internal static class ModelProgress
{
    internal static string FormatSize(long bytes) => bytes switch
    {
        >= 1_000_000_000 => $"{bytes / 1e9:F2} GB",
        >= 1_000_000 => $"{bytes / 1e6:F1} MB",
        >= 1_000 => $"{bytes / 1e3:F1} KB",
        _ => $"{bytes} B"
    };

    internal static Action<long> Track(string stage, ModelFile file, IProgress<JobProgress> progress)
    {
        long last = 0, first = 0, initial = 0;
        var label = $"{stage} {file.Name}";
        return bytes =>
        {
            if (last != 0 && bytes != file.Size && Stopwatch.GetElapsedTime(last).TotalMilliseconds < 150) return;
            last = Stopwatch.GetTimestamp();
            if (first == 0) (first, initial) = (last, bytes);
            var detail = $"{FormatSize(bytes)} / {FormatSize(file.Size)}";
            var seconds = Stopwatch.GetElapsedTime(first, last).TotalSeconds;
            if (seconds >= 1 && bytes > initial)
            {
                var rate = (bytes - initial) / seconds;
                var minutes = (file.Size - bytes) / rate / 60;
                detail += $"  ·  {FormatSize((long)rate)}/s";
                if (minutes >= 1) detail += $"  ·  约剩 {Math.Ceiling(minutes)} 分钟";
            }
            progress.Report(new(label, 100d * bytes / file.Size, detail));
        };
    }
}

internal sealed record ModelDownload(LocalModel Model, string Root, string Folder, long Remaining)
{
    internal string FilePath => Path.Combine(Folder, Model.File.Name);
    public string Action => Remaining == 0 ? "校验并使用" : $"确认下载 · {ModelProgress.FormatSize(Remaining)}";
    public string Hint => Remaining == 0 ? "文件已在本地，校验通过后即可使用。" :
        Remaining == Model.File.Size ? "下载后自动校验。中途取消会保留进度。" :
        $"将从上次中断处继续。若来源不支持续传，最多需重新接收 {Model.Size}。";

    internal static ModelDownload Inspect(LocalModel model, string root, IAppPaths paths)
    {
        if (!Path.IsPathFullyQualified(root) || !Directory.Exists(root))
            throw new DirectoryNotFoundException("保存位置不可用，请重新选择本地文件夹。");
        root = Path.GetFullPath(root);
        var folder = Path.Combine(root, $"{model.Repository.Split('/')[1]}-{model.Revision[..12]}");
        foreach (var reserved in new[] { paths.AppRoot, paths.DataRoot })
        {
            var prefix = Path.TrimEndingDirectorySeparator(reserved) + Path.DirectorySeparatorChar;
            if (folder.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("请将模型保存在软件目录和数据目录以外，避免升级或迁移时影响模型。");
        }
        CheckDestination(folder);
        var remaining = MissingBytes(folder, model.File);
        if (remaining > 0 && Path.GetPathRoot(root) is { Length: 3 } volume &&
            new DriveInfo(volume) is { DriveType: DriveType.Fixed } drive && drive.AvailableFreeSpace < remaining)
            throw new IOException($"磁盘空间不足，还需保存 {ModelProgress.FormatSize(remaining)}。请释放空间或更换位置。");
        return new(model, root, folder, remaining);
    }

    private static long MissingBytes(string folder, ModelFile file)
    {
        var path = Path.Combine(folder, file.Name);
        var final = new FileInfo(path);
        var part = new FileInfo(PartPath(path, file));
        RequireOrdinaryPath(final);
        RequireOrdinaryPath(part);
        if (final.Exists && final.Length != file.Size || part.Exists && part.Length > file.Size)
            throw new InvalidDataException($"保存位置中已有大小异常的 {file.Name} 或其下载片段，请更换目录。");
        return final.Exists ? 0 : file.Size - (part.Exists ? part.Length : 0);
    }

    private static string PartPath(string path, ModelFile file) => $"{path}.{file.Sha256[..12]}.part";

    private static void CheckDestination(string folder)
    {
        for (var directory = new DirectoryInfo(folder); directory is not null; directory = directory.Parent)
            RequireOrdinaryPath(directory);
    }

    private static void RequireOrdinaryPath(FileSystemInfo item)
    {
        if (item.Attributes != (FileAttributes)(-1) && item.Attributes.HasFlag(FileAttributes.ReparsePoint))
            throw new IOException("模型下载位置包含链接，请另选文件夹。");
    }

    internal async Task PrepareAsync(HttpClient client, IProgress<JobProgress> progress, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        CheckDestination(Folder);
        Directory.CreateDirectory(Folder);
        var file = Model.File;
        var missing = MissingBytes(Folder, file);
        if (missing > Remaining) throw new IOException("模型目录已发生变化，请重新确认下载。");
        var path = FilePath;
        if (File.Exists(path))
        {
            file.Verify(path, progress, token);
            return;
        }

        // Only the plugin's version-specific partial file is writable. Never replace a completed file.
        var part = PartPath(path, file);
        await using (var target = new FileStream(part, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None,
            81920, FileOptions.Asynchronous | FileOptions.SequentialScan))
        {
            if (target.Length != file.Size - missing)
                throw new IOException("模型目录已发生变化，请重新确认下载。");
            if (missing > 0)
            {
                var source = new Uri($"https://huggingface.co/{Model.Repository}/resolve/{Model.Revision}/{Uri.EscapeDataString(file.Name)}");
                var report = ModelProgress.Track("正在接收", file, progress);
                await ModelTransfer.DownloadAsync(client, source, target, file.Size, report, token);
            }
        }
        file.Verify(part, progress, token, publishTo: path);
    }
}

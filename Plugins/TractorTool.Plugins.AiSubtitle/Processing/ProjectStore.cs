using System.Globalization;
using System.Text;
using System.Text.Json;

namespace TractorTool.Plugins.AiSubtitle.Processing;

internal sealed record ProjectEntry(Guid Id, string Label);

internal sealed class ProjectStore(string pluginData)
{
    private readonly string _root = Path.Combine(pluginData, "Projects");

    internal void Save(SubtitleProject project)
    {
        var path = ProjectPath(project.Id);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        WriteAtomically(path, true, stream => JsonSerializer.Serialize(stream, project, JsonSerializerOptions.Web));
    }

    internal SubtitleProject Open(Guid id)
    {
        using var stream = File.OpenRead(ProjectPath(id));
        var project = JsonSerializer.Deserialize<SubtitleProject>(stream, JsonSerializerOptions.Web);
        if (project is not { SchemaVersion: 1, Lines.Length: > 0 } || project.Id != id ||
            string.IsNullOrWhiteSpace(project.MediaPath) || string.IsNullOrWhiteSpace(project.Language) ||
            project.Lines.Any(line => line is not { Start: not null, End: not null, Translations: not null } ||
                                      line.Translations.Values.Any(entry => entry?.Text is null)))
            throw new InvalidDataException("草稿数据不完整或版本不受支持。");
        return project;
    }

    private sealed record Header(string MediaPath, string TrackLabel);

    internal ProjectEntry[] List()
    {
        if (!Directory.Exists(_root)) return [];
        RejectLink(_root);
        var entries = new List<(DateTime Modified, ProjectEntry Entry)>();
        foreach (var directory in Directory.EnumerateDirectories(_root))
        {
            if (!Guid.TryParseExact(Path.GetFileName(directory), "N", out var id)) continue;
            try
            {
                var path = ProjectPath(id);
                if (!File.Exists(path)) continue;
                var modified = File.GetLastWriteTime(path);
                using var stream = File.OpenRead(path);
                var header = JsonSerializer.Deserialize<Header>(stream, JsonSerializerOptions.Web)
                    ?? throw new InvalidDataException("草稿为空。");
                var title = $"{Path.GetFileName(header.MediaPath)} · {header.TrackLabel} · {modified:yyyy-MM-dd HH:mm:ss}";
                entries.Add((modified, new(id, title)));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or JsonException)
            {
                // One damaged draft must not hide other recoverable projects.
                entries.Add((DateTime.MinValue, new(id, $"无法读取的草稿 · {id:N}")));
            }
        }
        return entries.OrderByDescending(item => item.Modified).Select(item => item.Entry).ToArray();
    }

    internal void Delete(Guid id)
    {
        var path = ProjectPath(id);
        File.Delete(path);
        var directory = Path.GetDirectoryName(path)!;
        if (Directory.Exists(directory) && !Directory.EnumerateFileSystemEntries(directory).Any())
            Directory.Delete(directory);
    }

    private string ProjectPath(Guid id)
    {
        var directory = Path.Combine(_root, id.ToString("N"));
        var path = Path.Combine(directory, "project.json");
        RejectLink(_root);
        RejectLink(directory);
        RejectLink(path);
        return path;
    }

    private static void RejectLink(string path)
    {
        var attributes = new FileInfo(path).Attributes;
        if (attributes != (FileAttributes)(-1) && attributes.HasFlag(FileAttributes.ReparsePoint))
            throw new InvalidDataException("草稿目录和文件不支持链接，请检查插件数据目录。");
    }

    internal static void Export(SubtitleProject project, SubtitleMode mode, string path, bool overwrite)
    {
        path = Path.GetFullPath(path);
        if (!Path.GetExtension(path).Equals(".srt", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("请选择 .srt 字幕文件。");
        if (path.Equals(Path.GetFullPath(project.MediaPath), StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("不能覆盖源文件，请选择其他字幕文件。");
        project.Validate(mode);
        WriteAtomically(path, overwrite, stream =>
        {
            using var writer = new StreamWriter(stream, new UTF8Encoding(false), leaveOpen: true) { NewLine = "\r\n" };
            var index = 0;
            foreach (var line in project.Dialogue)
            {
                writer.WriteLine((++index).ToString(CultureInfo.InvariantCulture));
                writer.WriteLine($"{line.Start} --> {line.End}");
                if (mode != SubtitleMode.Translated) WriteText(writer, line.Text);
                if (mode != SubtitleMode.Original) WriteText(writer, line.Translation);
                writer.WriteLine();
            }
        });
    }

    private static void WriteText(TextWriter writer, string text)
    {
        foreach (var line in text.ReplaceLineEndings("\n").Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
            writer.WriteLine(line);
    }

    private static void WriteAtomically(string path, bool overwrite, Action<Stream> write)
    {
        var temp = Path.Combine(Path.GetDirectoryName(path)!, $".{Guid.NewGuid():N}.tmp");
        var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        try
        {
            using (stream)
            {
                write(stream);
                stream.Flush(flushToDisk: true);
            }
            File.Move(temp, path, overwrite);
        }
        catch
        {
            File.Delete(temp);
            throw;
        }
    }
}

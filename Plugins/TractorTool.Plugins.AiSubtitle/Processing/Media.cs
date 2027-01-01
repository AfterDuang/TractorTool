using System.Globalization;
using System.Text.Json;
using TractorTool.Contracts.Packages;
using TractorTool.Contracts.Processes;

namespace TractorTool.Plugins.AiSubtitle.Processing;

internal sealed record SpeechLanguage(string Code, string Name, params string[] Tags)
{
    internal static readonly SpeechLanguage[] Options =
    [
        new("auto", "自动"), new("zh", "中文", "zho", "chi", "cmn"), new("en", "英语", "eng"),
        new("ja", "日语", "jpn"), new("ko", "韩语", "kor"), new("fr", "法语", "fra", "fre"),
        new("de", "德语", "deu", "ger"), new("it", "意大利语", "ita"), new("es", "西班牙语", "spa"),
        new("pt", "葡萄牙语", "por"), new("el", "希腊语", "ell", "gre"), new("nl", "荷兰语", "nld", "dut"),
        new("pl", "波兰语", "pol"), new("vi", "越南语", "vie"), new("ar", "阿拉伯语", "ara")
    ];

    internal static SpeechLanguage? FromTag(string? tag)
    {
        var code = tag?.Split(['-', '_'], 2)[0].ToLowerInvariant();
        return Options.FirstOrDefault(language => language.Code == code || language.Tags.Contains(code));
    }
}

internal sealed record AudioTrack(int Index, string Label, long OffsetMs, SpeechLanguage? Language);
internal sealed record MediaInfo(long DurationMs, AudioTrack[] Tracks);

internal static class Media
{
    internal static readonly PackageReference Package = new("FFmpeg", "9.0.2");

    internal static async Task<MediaInfo> ProbeAsync(IProcessRunner runner, IPackageLease lease, string path,
        CancellationToken token)
    {
        if (!Path.IsPathFullyQualified(path) || !File.Exists(path))
            throw new InvalidDataException("找不到媒体文件，请重新选择。");

        var result = await runner.RunAsync(new(lease.Tools["ffprobe"],
            ["-v", "error", "-protocol_whitelist", "file", "-show_entries",
                "stream=index,codec_name,codec_type,start_time,duration,channels:stream_tags=language,title:format=start_time,duration",
                "-of", "json", path]) { Timeout = TimeSpan.FromSeconds(45) }, token).ConfigureAwait(false);
        if (result.ExitCode != 0 || result.StandardOutputTruncated)
            throw new InvalidDataException("无法读取媒体信息，请检查文件是否完整、格式是否受支持。");

        using var document = JsonDocument.Parse(result.StandardOutput);
        var root = document.RootElement;
        if (!root.TryGetProperty("streams", out var entries) || entries.ValueKind != JsonValueKind.Array)
            throw new InvalidDataException("媒体文件缺少可读取的流信息。");

        var streams = entries.EnumerateArray().Where(s => Field(s, "codec_type") is "audio" or "video").ToArray();
        root.TryGetProperty("format", out var format);
        var origin = Milliseconds(format, "start_time") ?? streams.Min(s => Milliseconds(s, "start_time")) ?? 0;
        var tracks = streams.Where(s => Field(s, "codec_type") == "audio").Select((stream, i) =>
        {
            stream.TryGetProperty("tags", out var tags);
            var language = Field(tags, "language")?.Trim();
            var channels = Field(stream, "channels");
            string?[] details = [$"音轨 {i + 1}", language == "und" ? null : language, Field(tags, "title"),
                Field(stream, "codec_name"), channels is null ? null : $"{channels} 声道"];
            var offset = (Milliseconds(stream, "start_time") ?? origin) - origin;
            return new AudioTrack(stream.GetProperty("index").GetInt32(),
                string.Join(" · ", details.Where(d => !string.IsNullOrWhiteSpace(d))), offset, SpeechLanguage.FromTag(language));
        }).ToArray();
        if (tracks.Length == 0)
            throw new InvalidDataException("文件没有音轨，请选择带有对白的视频或音频。");

        var duration = Milliseconds(format, "duration") ??
            streams.Max(s => (Milliseconds(s, "start_time") ?? origin) - origin + Milliseconds(s, "duration"));
        return new(Math.Max(0, duration ?? 0), tracks);
    }

    private static string? Field(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value) ? value.ToString() : null;

    private static long? Milliseconds(JsonElement element, string name) =>
        decimal.TryParse(Field(element, name), NumberStyles.Float, CultureInfo.InvariantCulture, out var seconds)
            ? (long)Math.Round(seconds * 1000) : null;

    internal static async Task ExtractAsync(IProcessRunner runner, IPackageLease lease, string path, AudioTrack track,
        string output, Action<long> progress, CancellationToken token)
    {
        const string prefix = "out_time_us=";
        var lines = new OutputLines(line =>
        {
            if (line.StartsWith(prefix, StringComparison.Ordinal) &&
                long.TryParse(line.AsSpan(prefix.Length), CultureInfo.InvariantCulture, out var us) && us >= 0)
                progress(us / 1000);
        });
        // Rebase only the first timestamp. Resampling fills gaps; the project restores the track offset once.
        var result = await runner.RunAsync(new(lease.Tools["ffmpeg"],
            ["-nostdin", "-v", "error", "-xerror", "-n", "-progress", "pipe:1", "-nostats", "-copyts",
                "-protocol_whitelist", "file", "-i", path, "-map", $"0:{track.Index}", "-vn", "-sn", "-dn",
                "-af", "asetpts=PTS-STARTPTS,aresample=16000:async=1:first_pts=0", "-ac", "1", "-f", "s16le", output])
        {
            StandardOutputReceived = lines.Read
        }, token).ConfigureAwait(false);
        lines.Finish();
        if (result.ExitCode != 0)
            throw new InvalidDataException("提取音轨失败，请检查磁盘空间或选择其他音轨。");
        var pcm = new FileInfo(output);
        if (!pcm.Exists || pcm.Length == 0 || pcm.Length % 2 != 0)
            throw new InvalidDataException("音轨为空或不完整，请选择其他音轨。");
    }
}

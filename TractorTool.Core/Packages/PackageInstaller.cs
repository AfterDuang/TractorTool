using System.Net;
using System.Text.Json;
using TractorTool.Contracts.Packages;
using TractorTool.Contracts.Processes;

namespace TractorTool.Core.Packages;

internal sealed class PackageInstaller(HttpClient http, IProcessRunner processes)
{
    internal async Task<PackageDefinition> ResolveGitHubAsync(PackageReference package, PackageDownload recipe, CancellationToken stopping)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(stopping);
        timeout.CancelAfter(TimeSpan.FromSeconds(15));
        var token = timeout.Token;
        try
        {
            var endpoint = new Uri(DependencySource.ApiUri(recipe.Source), $"repos/{recipe.Repository}/releases/tags/{Uri.EscapeDataString(recipe.Tag)}");
            using var request = new HttpRequestMessage(HttpMethod.Get, endpoint);
            request.Headers.UserAgent.ParseAdd("TractorTool/0.1");
            request.Headers.Accept.ParseAdd("application/vnd.github+json");
            using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
            if (response.StatusCode == HttpStatusCode.NotFound) throw new InvalidDataException($"GitHub 未找到 {recipe.Repository} 的 Release {recipe.Tag}；标签必须发布 ZIP 附件。");
            if (response.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.TooManyRequests)
                throw new HttpRequestException("GitHub 拒绝访问或请求额度已用完，请稍后重试。", null, response.StatusCode);
            response.EnsureSuccessStatusCode();
            if (response.RequestMessage?.RequestUri?.GetLeftPart(UriPartial.Authority) != endpoint.GetLeftPart(UriPartial.Authority))
                throw new InvalidDataException("GitHub API 不能重定向至其他站点或协议。");
            const int maxBytes = 2 * 1024 * 1024;
            if (response.Content.Headers.ContentLength > maxBytes) throw new InvalidDataException("GitHub Release 资料过大。");
            await using var input = await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
            using var content = new MemoryStream();
            var buffer = new byte[16384]; int count;
            while ((count = await input.ReadAsync(buffer, token).ConfigureAwait(false)) != 0)
            {
                if (content.Length + count > maxBytes) throw new InvalidDataException("GitHub Release 资料过大。");
                content.Write(buffer, 0, count);
            }
            using var json = JsonDocument.Parse(content.ToArray());
            var release = json.RootElement;
            if (release.GetProperty("tag_name").GetString() != recipe.Tag || release.GetProperty("draft").GetBoolean())
                throw new InvalidDataException("GitHub Release 标签不匹配或尚未发布。");
            var assets = release.GetProperty("assets").EnumerateArray().Where(a => a.GetProperty("name").GetString() == recipe.Asset).ToArray();
            if (assets.Length != 1) throw new InvalidDataException($"GitHub Release 未提供唯一附件 {recipe.Asset}。");
            var asset = assets[0];
            var definition = recipe.Definition(package);
            if (asset.GetProperty("state").GetString() != "uploaded" || asset.GetProperty("size").GetInt64() is <= 0 or > PackageFiles.MaxDownload ||
                !Uri.TryCreate(asset.GetProperty("browser_download_url").GetString(), UriKind.Absolute, out var download) || download != definition.DownloadUri)
                throw new InvalidDataException("GitHub 附件地址、状态或大小与声明不符。");
            if (asset.TryGetProperty("digest", out var digest) && digest.ValueKind == JsonValueKind.String &&
                !string.Equals(digest.GetString(), "sha256:" + recipe.Sha256, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("GitHub 附件校验值与插件声明不符。");
            return PackageDefinitions.Snapshot(definition);
        }
        catch (OperationCanceledException ex) when (!stopping.IsCancellationRequested)
        { throw new TimeoutException("查询 GitHub Release 超时，请重试。", ex); }
    }

    internal async Task<long> PrepareAsync(PackageDefinition definition, string work, string staging,
        Action<PackagePhase> setPhase, Action<long, long?, bool> reportDownload, CancellationToken token)
    {
        long installedBytes;
        if (definition.Archives.Count == 0)
        {
            var zip = Path.Combine(work, "download.zip");
            await DownloadArchiveAsync(definition.DownloadUri, definition.Sha256, zip, 0, true).ConfigureAwait(false);
            setPhase(PackagePhase.Installing);
            Directory.CreateDirectory(staging);
            installedBytes = await PackageFiles.ExtractAsync(zip, staging, token).ConfigureAwait(false);
        }
        else
        {
            List<(string Path, PackageArchive Definition)> archives = [];
            long downloaded = 0;
            foreach (var archive in definition.Archives)
            {
                var zip = Path.Combine(work, $"download-{archives.Count}.zip");
                downloaded += await DownloadArchiveAsync(archive.Url, archive.Sha256, zip, downloaded,
                    archives.Count == definition.Archives.Count - 1).ConfigureAwait(false);
                archives.Add((zip, archive));
            }
            setPhase(PackagePhase.Installing);
            Directory.CreateDirectory(staging);
            installedBytes = await PackageFiles.ExtractMappedAsync(archives, staging, token).ConfigureAwait(false);
        }

        var hashes = await ProbeToolsAsync(definition, staging, token).ConfigureAwait(false);
        var manifestHash = definition.Kind == PackageKind.NativeLibrary
            ? await NativePackageIntegrity.WriteAsync(staging, definition, token).ConfigureAwait(false) : null;
        await PackageReceipt.WriteAsync(staging, definition, hashes, installedBytes, manifestHash, token).ConfigureAwait(false);
        return installedBytes;

        async Task<long> DownloadArchiveAsync(Uri url, string sha256, string destination, long downloadedBefore, bool lastArchive)
        {
            try
            {
                setPhase(PackagePhase.Downloading);
                using var response = await http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
                response.EnsureSuccessStatusCode();
                var resolved = response.RequestMessage?.RequestUri;
                if (resolved is not { Scheme: "https" }) throw new InvalidDataException("下载不能重定向到非 HTTPS 地址。");
                if (definition.Archives.Count != 0)
                    PackageArchiveDefinitions.ValidateDownloadUri(definition.SourceKind, definition.SourceUri, resolved);
                var received = await SaveArchiveAsync(response.Content, destination, downloadedBefore, lastArchive,
                    reportDownload, token).ConfigureAwait(false);
                setPhase(PackagePhase.Verifying);
                var hash = await PackageFiles.HashAsync(destination, token).ConfigureAwait(false);
                if (!string.Equals(hash, sha256, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("SHA-256 校验失败，未安装下载内容。");
                return received;
            }
            catch (OperationCanceledException ex) when (definition.Archives.Count != 0 && !token.IsCancellationRequested)
            { throw new TimeoutException($"下载归档 {url} 超时，请重试。", ex); }
            catch (HttpRequestException ex) when (definition.Archives.Count != 0)
            { throw new HttpRequestException($"下载归档 {url} 失败：{ex.Message}", ex, ex.StatusCode); }
            catch (InvalidDataException ex) when (definition.Archives.Count != 0)
            { throw new InvalidDataException($"下载归档 {url} 失败：{ex.Message}", ex); }
            catch (IOException ex) when (definition.Archives.Count != 0)
            { throw new IOException($"下载归档 {url} 失败：{ex.Message}", ex); }
        }
    }

    private static async Task<long> SaveArchiveAsync(HttpContent content, string destination, long downloadedBefore,
        bool lastArchive, Action<long, long?, bool> reportDownload, CancellationToken token)
    {
        var length = content.Headers.ContentLength;
        var remaining = PackageFiles.MaxDownload - downloadedBefore;
        if (length > remaining) throw new InvalidDataException("下载总大小超过限制。");
        var total = lastArchive ? downloadedBefore + length : null;
        long received = 0, lastNotification = 0;
        await using var input = await content.ReadAsStreamAsync(token).ConfigureAwait(false);
        await using var output = new FileStream(destination, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, true);
        var buffer = new byte[81920];
        int count;
        while ((count = await input.ReadAsync(buffer, token).ConfigureAwait(false)) != 0)
        {
            received += count;
            if (received > remaining) throw new InvalidDataException("下载总大小超过限制。");
            await output.WriteAsync(buffer.AsMemory(0, count), token).ConfigureAwait(false);
            // Keep accurate byte counts even between throttled notifications.
            var notify = Environment.TickCount64 - lastNotification >= 100;
            reportDownload(downloadedBefore + received, total, notify);
            if (notify) lastNotification = Environment.TickCount64;
        }
        if (length is not null && received != length) throw new InvalidDataException("下载不完整。");
        return received;
    }

    private async Task<Dictionary<string, string>> ProbeToolsAsync(PackageDefinition definition, string staging, CancellationToken token)
    {
        Dictionary<string, string> hashes = [];
        foreach (var (name, tool) in definition.Tools)
        {
            var path = PackageFiles.SafePath(staging, tool.Path);
            if (!File.Exists(path)) throw new InvalidDataException($"工具包缺少 {name}。");
            // Missing arguments retain compatibility with existing plugin declarations and installed receipts.
            var result = await processes.RunAsync(new(path, tool.Arguments ?? ["-version"])
                { Timeout = TimeSpan.FromSeconds(15), OutputLimit = 16384 }, token).ConfigureAwait(false);
            var output = tool.Output == "stderr" ? result.StandardError : result.StandardOutput;
            var truncated = tool.Output == "stderr" ? result.StandardErrorTruncated : result.StandardOutputTruncated;
            if (result.ExitCode != 0 || truncated || !output.Replace("\r\n", "\n").StartsWith(
                tool.VersionPrefix.Replace("\r\n", "\n"), StringComparison.Ordinal))
                throw new InvalidDataException($"{name} 版本检查失败。");
            hashes[name] = await PackageFiles.HashAsync(path, token).ConfigureAwait(false);
        }
        return hashes;
    }
}

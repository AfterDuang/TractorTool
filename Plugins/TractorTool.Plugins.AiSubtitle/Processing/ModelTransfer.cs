using System.Net;
using System.Net.Http.Headers;

namespace TractorTool.Plugins.AiSubtitle.Processing;

internal static class ModelTransfer
{
    private static readonly TimeSpan IdleTimeout = TimeSpan.FromMinutes(1);

    internal static async Task DownloadAsync(HttpClient client, Uri source, FileStream target, long size,
        Action<long> report, CancellationToken token)
    {
        var offset = target.Length;
        using var request = new HttpRequestMessage(HttpMethod.Get, source);
        if (offset > 0) request.Headers.Range = new RangeHeaderValue(offset, null);
        using var idle = CancellationTokenSource.CreateLinkedTokenSource(token);
        try
        {
            idle.CancelAfter(IdleTimeout);
            using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, idle.Token)
                .ConfigureAwait(false);
            response.EnsureSuccessStatusCode();
            var headers = response.Content.Headers;
            if ((response.RequestMessage?.RequestUri ?? source).Scheme != Uri.UriSchemeHttps ||
                headers.ContentType?.MediaType?.ToLowerInvariant() is "text/html" or "application/xhtml+xml" ||
                headers.ContentEncoding.Any(value => !value.Equals("identity", StringComparison.OrdinalIgnoreCase)))
                throw new InvalidDataException("模型来源返回的不是原始文件，请检查网络或代理设置。");

            var partial = response.StatusCode == HttpStatusCode.PartialContent;
            var range = headers.ContentRange;
            if (partial
                ? offset == 0 || range is null || !range.Unit.Equals("bytes", StringComparison.OrdinalIgnoreCase) ||
                  range.From != offset || range.To != size - 1 || range.Length != size
                : response.StatusCode != HttpStatusCode.OK || headers.Contains("Content-Range"))
                throw new InvalidDataException("模型来源返回的文件范围不符，请重试。");

            var position = partial ? offset : 0;
            if (headers.ContentLength is long length && length != size - position)
                throw new InvalidDataException("模型来源返回的文件大小与清单不符，请检查模型版本。");

            await using var input = await response.Content.ReadAsStreamAsync(idle.Token).ConfigureAwait(false);
            var buffer = new byte[81920];
            target.Position = offset;
            report(position);
            while (true)
            {
                idle.CancelAfter(IdleTimeout);
                var count = await input.ReadAsync(buffer, idle.Token).ConfigureAwait(false);
                idle.CancelAfter(Timeout.InfiniteTimeSpan);
                if (count == 0) break;
                if (count > size - position) throw new InvalidDataException("模型文件超过清单大小，已停止下载。");

                // A server may ignore Range. Keep the local prefix until the full response catches up.
                var skip = (int)Math.Clamp(offset - position, 0, count);
                position += count;
                if (skip < count)
                    await target.WriteAsync(buffer.AsMemory(skip, count - skip), token).ConfigureAwait(false);
                report(position);
            }
            token.ThrowIfCancellationRequested();
            if (position != size) throw new InvalidDataException("模型文件下载不完整，请重试以继续下载。");
        }
        catch (OperationCanceledException)
        {
            token.ThrowIfCancellationRequested();
            throw new TimeoutException("模型下载超时，请检查网络后重试。");
        }
        catch (HttpRequestException ex)
        {
            // Redirect targets may contain signed URLs. Only expose the HTTP status.
            var status = ex.StatusCode is { } code ? $"（HTTP {(int)code}）" : "";
            throw new HttpRequestException($"模型下载失败{status}，请检查网络或代理设置后重试。", null, ex.StatusCode);
        }
        catch (HttpIOException)
        {
            throw new HttpRequestException("模型下载连接中断，请检查网络后重试。");
        }
    }
}

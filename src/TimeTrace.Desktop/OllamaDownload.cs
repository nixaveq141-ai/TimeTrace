using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;

namespace TimeTrace.Desktop;

internal sealed class OllamaDownload(HttpClient client, TimeSpan? speedWindow = null)
{
    private const int MinimumBytesPerSecond = 512 * 1024;
    private const int ProbeBytes = 512 * 1024;
    private readonly TimeSpan directSpeedWindow = speedWindow ?? TimeSpan.FromSeconds(10);
    private static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(12);
    private static readonly TimeSpan ProbeTimeout = TimeSpan.FromSeconds(6);

    internal async Task FetchAsync(Uri official, IReadOnlyList<Uri> mirrors, string path, string sha256,
        long? size, string label, IProgress<string> progress, CancellationToken token)
    {
        if (await TrySourceAsync(official, watchSpeed: true)) return;

        progress.Report($"{label}直连较慢或不可用，正在测速选择镜像…");
        var sampled = await Task.WhenAll(mirrors.Select(uri => ProbeAsync(uri, size, token)));
        foreach (var source in sampled.Where(sample => sample.BytesPerSecond >= 0)
                     .OrderByDescending(sample => sample.BytesPerSecond).Select(sample => sample.Source)
                     .Append(official))
        {
            if (await TrySourceAsync(source, watchSpeed: false)) return;
        }
        throw new IOException($"无法下载或校验{label}，请检查网络和可用磁盘空间后重试。");

        async Task<bool> TrySourceAsync(Uri source, bool watchSpeed)
        {
            token.ThrowIfCancellationRequested();
            try
            {
                progress.Report($"正在从 {source.Host} 下载{label}…");
                var resumed = await TransferAsync(source, path, size, label, progress, watchSpeed, token);
                if (await MatchesDigestAsync()) return true;
                File.Delete(path);
                if (!resumed) return false;
                await TransferAsync(source, path, size, label, progress, watchSpeed, token);
                if (await MatchesDigestAsync()) return true;
            }
            catch (Exception error) when (!token.IsCancellationRequested &&
                error is HttpRequestException or IOException or InvalidDataException or OperationCanceledException)
            {
                if (error is InvalidDataException) File.Delete(path);
                return false;
            }
            File.Delete(path);
            return false;
        }

        async Task<bool> MatchesDigestAsync()
        {
            await using var file = File.OpenRead(path);
            return string.Equals(Convert.ToHexString(await SHA256.HashDataAsync(file, token)), sha256,
                StringComparison.OrdinalIgnoreCase);
        }
    }

    private async Task<(Uri Source, double BytesPerSecond)> ProbeAsync(Uri source, long? size,
        CancellationToken token)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(ProbeTimeout);
        var clock = Stopwatch.StartNew();
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, source);
            var sample = (int)Math.Min(size ?? ProbeBytes, ProbeBytes);
            request.Headers.Range = new RangeHeaderValue(0, sample - 1);
            using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, deadline.Token);
            if (response.StatusCode == HttpStatusCode.OK) return (source, 0);
            if (!MatchesRange(response, 0, size) || response.Content.Headers.ContentRange?.To != sample - 1)
                return (source, -1);
            await using var input = await response.Content.ReadAsStreamAsync(deadline.Token);
            var buffer = new byte[sample];
            int read = await input.ReadAtLeastAsync(buffer, sample, false, deadline.Token);
            return (source, read == sample ? read / clock.Elapsed.TotalSeconds : -1);
        }
        catch (Exception error) when (!token.IsCancellationRequested &&
            error is HttpRequestException or IOException or OperationCanceledException)
        {
            return (source, -1);
        }
    }

    private async Task<bool> TransferAsync(Uri source, string path, long? size, string label, IProgress<string> progress,
        bool watchSpeed, CancellationToken token)
    {
        await using var output = new FileStream(path, FileMode.OpenOrCreate, FileAccess.Write, FileShare.None,
            128 * 1024, useAsync: true);
        long offset = output.Length;
        if (size == offset) return offset > 0;

        using var request = new HttpRequestMessage(HttpMethod.Get, source);
        if (offset > 0) request.Headers.Range = new RangeHeaderValue(offset, null);
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(RequestTimeout);
        using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, deadline.Token);
        if (response.StatusCode == HttpStatusCode.RequestedRangeNotSatisfiable &&
            response.Content.Headers.ContentRange?.Length == offset && size is null)
            return offset > 0; // A previous attempt may already have received the whole archive.

        response.EnsureSuccessStatusCode();
        long? total;
        if (response.StatusCode == HttpStatusCode.OK)
        {
            if (size is long expected && response.Content.Headers.ContentLength is long actual && actual != expected)
                throw new InvalidDataException("下载文件大小不符。");
            output.SetLength(0);
            offset = 0;
            total = size ?? response.Content.Headers.ContentLength;
        }
        else if (MatchesRange(response, offset, size) && response.Content.Headers.ContentRange is { } range &&
            range.To == range.Length - 1)
        {
            total = range.Length;
        }
        else
        {
            throw new InvalidDataException("下载来源返回了错误的文件范围。");
        }

        output.Position = offset;
        await using var input = await response.Content.ReadAsStreamAsync(deadline.Token);
        var buffer = new byte[128 * 1024];
        var window = Stopwatch.StartNew();
        var lastUpdate = Stopwatch.StartNew();
        long windowStart = offset;
        long received = offset;
        while (true)
        {
            var elapsed = window.Elapsed;
            if (watchSpeed && elapsed >= directSpeedWindow)
            {
                if (received - windowStart < MinimumBytesPerSecond * elapsed.TotalSeconds)
                    throw new IOException("直连下载低于速度阈值。");
                windowStart = received;
                window.Restart();
            }
            deadline.CancelAfter(watchSpeed ? directSpeedWindow : RequestTimeout);
            int count = await input.ReadAsync(buffer, deadline.Token);
            if (count == 0) break;
            received += count;
            if (received > total) throw new InvalidDataException("下载文件大小超出预期。");
            await output.WriteAsync(buffer.AsMemory(0, count), token);
            if (total is > 0 && lastUpdate.ElapsedMilliseconds >= 250)
            {
                progress.Report($"正在从 {source.Host} 下载{label}… {received / (double)total.Value:P0}");
                lastUpdate.Restart();
            }
        }
        if (total is long length && received != length) throw new IOException("下载提前结束。");
        return offset > 0;
    }

    private static bool MatchesRange(HttpResponseMessage response, long offset, long? size) =>
        response.StatusCode == HttpStatusCode.PartialContent &&
        response.Content.Headers.ContentRange is { Unit: "bytes", Length: not null } range &&
        range.From == offset && range.To >= offset && (size is null || range.Length == size);
}

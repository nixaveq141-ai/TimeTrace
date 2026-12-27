using System.IO;
using System.Net.Http;

namespace TimeTrace.Desktop;

internal static class CloudBackupDownload
{
    internal const long MaxBytes = 256L << 20;

    internal static async Task CopyAsync(HttpContent content, string destination, long limit, CancellationToken token,
        IProgress<int>? progress = null)
    {
        var declared = content.Headers.ContentLength;
        if (declared > limit) throw new InvalidDataException("云备份超过大小上限。");
        token.ThrowIfCancellationRequested();
        await using var input = await content.ReadAsStreamAsync(token).ConfigureAwait(false);
        await using var output = new FileStream(destination, FileMode.CreateNew, FileAccess.Write, FileShare.None,
            bufferSize: 64 * 1024, useAsync: true);
        var buffer = new byte[64 * 1024];
        long total = 0;
        var percent = -1;
        int count;
        while ((count = await input.ReadAsync(buffer, token).ConfigureAwait(false)) != 0)
        {
            total += count;
            if (total > limit) throw new InvalidDataException("云备份超过大小上限。");
            await output.WriteAsync(buffer.AsMemory(0, count), token).ConfigureAwait(false);
            if (declared is > 0 && (int)(total * 100 / declared.Value) is var next && next > percent && next <= 100)
            {
                percent = next;
                progress?.Report(percent);
            }
        }
        if (declared is not null && declared != total)
            throw new InvalidDataException("云备份下载不完整。");
    }
}

using System.IO;
using System.Net;
using System.Net.Http;

namespace TimeTrace.Desktop;

internal sealed class CloudBackupUpload(FileStream input, IProgress<int>? progress) : HttpContent
{
    protected override bool TryComputeLength(out long length)
    {
        length = input.Length;
        return true;
    }

    protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context) =>
        SerializeToStreamAsync(stream, context, CancellationToken.None);

    protected override async Task SerializeToStreamAsync(Stream stream, TransportContext? context, CancellationToken token)
    {
        input.Position = 0;
        var buffer = new byte[64 * 1024];
        var percent = -1;
        int count;
        while ((count = await input.ReadAsync(buffer, token).ConfigureAwait(false)) != 0)
        {
            await stream.WriteAsync(buffer.AsMemory(0, count), token).ConfigureAwait(false);
            var next = (int)(input.Position * 100 / input.Length);
            if (next <= percent) continue;
            percent = next;
            progress?.Report(percent);
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) input.Dispose();
        base.Dispose(disposing);
    }
}

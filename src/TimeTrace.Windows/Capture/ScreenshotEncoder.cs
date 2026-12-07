using System.IO;
using Windows.Graphics.Imaging;
using Windows.Storage.Streams;

namespace TimeTrace.Windows.Capture;

public sealed record Screenshot(int Width, int Height, byte[] Jpeg);

internal static class ScreenshotEncoder
{
    private const int MaximumEdge = 1600;

    internal static async Task<Screenshot> EncodeAsync(SoftwareBitmap bitmap, CancellationToken cancellation)
    {
        cancellation.ThrowIfCancellationRequested();
        var scale = Math.Min(1.0, MaximumEdge / (double)Math.Max(bitmap.PixelWidth, bitmap.PixelHeight));
        var width = Math.Max(1, (int)Math.Round(bitmap.PixelWidth * scale));
        var height = Math.Max(1, (int)Math.Round(bitmap.PixelHeight * scale));

        using var stream = new InMemoryRandomAccessStream();
        var encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.JpegEncoderId, stream)
            .AsTask(cancellation).ConfigureAwait(false);
        encoder.SetSoftwareBitmap(bitmap);
        encoder.BitmapTransform.ScaledWidth = (uint)width;
        encoder.BitmapTransform.ScaledHeight = (uint)height;
        encoder.BitmapTransform.InterpolationMode = BitmapInterpolationMode.Fant;
        await encoder.FlushAsync().AsTask(cancellation).ConfigureAwait(false);

        using var input = stream.GetInputStreamAt(0);
        using var reader = new DataReader(input);
        var length = checked((uint)stream.Size);
        if (await reader.LoadAsync(length).AsTask(cancellation).ConfigureAwait(false) != length)
        {
            throw new IOException("未能读出完整的截图编码。");
        }

        var jpeg = new byte[length];
        reader.ReadBytes(jpeg);
        return new Screenshot(width, height, jpeg);
    }
}

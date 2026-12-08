using TimeTrace.Windows.Capture;
using TimeTrace.Core;
using Windows.Graphics.Imaging;
using Windows.Storage.Streams;
using Xunit;

namespace TimeTrace.Tests;

public sealed class ScreenshotEncoderTests
{
    [Theory]
    [InlineData(1920, 1080, 1600, 900)]
    [InlineData(1080, 1920, 900, 1600)]
    [InlineData(640, 480, 640, 480)]
    public async Task EncodesJpegInMemoryWithoutUpscaling(int width, int height, int expectedWidth, int expectedHeight)
    {
        var cancellation = TestContext.Current.CancellationToken;
        using var bitmap = new SoftwareBitmap(BitmapPixelFormat.Bgra8, width, height, BitmapAlphaMode.Ignore);
        var screenshot = await ScreenshotEncoder.EncodeAsync(bitmap, cancellation);

        using var stream = new InMemoryRandomAccessStream();
        using (var writer = new DataWriter(stream))
        {
            writer.WriteBytes(screenshot.Jpeg);
            await writer.StoreAsync().AsTask(cancellation);
            writer.DetachStream();
        }

        stream.Seek(0);
        var decoder = await BitmapDecoder.CreateAsync(BitmapDecoder.JpegDecoderId, stream).AsTask(cancellation);
        Assert.Equal((uint)expectedWidth, decoder.PixelWidth);
        Assert.Equal((uint)expectedHeight, decoder.PixelHeight);
        Assert.Equal(expectedWidth, screenshot.Width);
        Assert.Equal(expectedHeight, screenshot.Height);
    }

    [Fact]
    public async Task ScheduledEncodingProvidesAFingerprintFromTheActualThumbnail()
    {
        using var bitmap = new SoftwareBitmap(BitmapPixelFormat.Bgra8, 64, 48, BitmapAlphaMode.Ignore);
        var screenshot = await ScreenshotEncoder.EncodeAsync(bitmap, TestContext.Current.CancellationToken,
            includeFingerprint: true);

        var fingerprint = Assert.IsType<FrameFingerprint>(screenshot.Fingerprint);
        Assert.True(fingerprint.IsSimilarTo(FrameFingerprint.FromBgra(new byte[FrameFingerprint.Edge * FrameFingerprint.Edge * 4])));
    }

    [Fact]
    public async Task CancelledEncodingDoesNotReturnAnImage()
    {
        using var bitmap = new SoftwareBitmap(BitmapPixelFormat.Bgra8, 16, 16, BitmapAlphaMode.Ignore);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => ScreenshotEncoder.EncodeAsync(bitmap, new CancellationToken(canceled: true)));
    }
}

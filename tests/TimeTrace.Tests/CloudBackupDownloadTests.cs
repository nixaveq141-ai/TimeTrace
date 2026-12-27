using System.Net.Http;
using TimeTrace.Desktop;
using Xunit;

namespace TimeTrace.Tests;

public sealed class CloudBackupDownloadTests
{
    [Theory]
    [InlineData(4, 3)]
    [InlineData(2, 3)]
    [InlineData(3, 2)]
    public async Task RejectsOversizedOrIncompleteBodies(int declared, int actual)
    {
        var destination = Path.Combine(Path.GetTempPath(), $"timetrace-download-{Guid.NewGuid():N}");
        using var content = new StreamContent(new MemoryStream(new byte[actual]));
        content.Headers.ContentLength = declared;
        try
        {
            await Assert.ThrowsAsync<InvalidDataException>(() => CloudBackupDownload.CopyAsync(
                content, destination, 3, TestContext.Current.CancellationToken));
            if (declared > 3) Assert.False(File.Exists(destination));
        }
        finally { File.Delete(destination); }
    }

    [Fact]
    public async Task UploadReportsProgressAndPreservesTheBody()
    {
        var path = Path.GetTempFileName();
        try
        {
            byte[] bytes = [1, 2, 3];
            await File.WriteAllBytesAsync(path, bytes, TestContext.Current.CancellationToken);
            var progress = new UploadProgress();
            using var upload = new CloudBackupUpload(File.OpenRead(path), progress);
            using var received = new MemoryStream();
            Assert.Equal(bytes.Length, upload.Headers.ContentLength);
            await upload.CopyToAsync(received, TestContext.Current.CancellationToken);
            Assert.Equal(bytes, received.ToArray());
            Assert.Equal(100, progress.Percent);
            using var cancellation = new CancellationTokenSource();
            cancellation.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => upload.CopyToAsync(received, cancellation.Token));
        }
        finally { File.Delete(path); }
    }

    private sealed class UploadProgress : IProgress<int>
    {
        public int Percent { get; private set; }
        public void Report(int value) => Percent = value;
    }

    [Fact]
    public async Task CopiesAResponseAndHonorsCancellation()
    {
        var destination = Path.Combine(Path.GetTempPath(), $"timetrace-download-{Guid.NewGuid():N}");
        using var content = new StreamContent(new MemoryStream([1, 2, 3]));
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        try
        {
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => CloudBackupDownload.CopyAsync(
                content, destination, 3, cancelled.Token));
            File.Delete(destination);
            using var next = new StreamContent(new MemoryStream([1, 2, 3]));
            await CloudBackupDownload.CopyAsync(next, destination, 3, TestContext.Current.CancellationToken);
            Assert.Equal(new byte[] { 1, 2, 3 }, File.ReadAllBytes(destination));
        }
        finally { File.Delete(destination); }
    }
}

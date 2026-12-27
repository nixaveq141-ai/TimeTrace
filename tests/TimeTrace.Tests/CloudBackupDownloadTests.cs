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

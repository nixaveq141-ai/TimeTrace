using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using TimeTrace.Desktop;
using Xunit;

namespace TimeTrace.Tests;

public sealed class OllamaDownloadTests
{
    private static readonly Uri Official = new("https://official.example/file");
    private static readonly Uri Fast = new("https://fast.example/file");
    private static readonly Uri Slow = new("https://slow.example/file");
    private static readonly byte[] Data = [1, 2, 3, 4];
    private static readonly string Digest = Convert.ToHexString(SHA256.HashData(Data));

    [Fact]
    public async Task HealthyDirectDownloadDoesNotContactMirrors()
    {
        using var client = new HttpClient(new Handler((request, _) =>
        {
            Assert.Equal(Official, request.RequestUri);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(Data) });
        }));

        await CheckDownloadAsync(new OllamaDownload(client), [Fast, Slow]);
    }

    [Fact]
    public async Task StalledDirectDownloadResumesFromTheFastestMirror()
    {
        using var client = new HttpClient(new Handler(async (request, token) =>
        {
            if (request.RequestUri == Official)
            {
                var content = new StreamContent(new StalledStream());
                content.Headers.ContentLength = Data.Length;
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = content };
            }
            if (request.Headers.Range?.Ranges.Single().To == Data.Length - 1)
            {
                if (request.RequestUri == Slow) await Task.Delay(150, token);
                return Partial(0);
            }

            Assert.Equal(Fast, request.RequestUri);
            Assert.Equal(1L, request.Headers.Range!.Ranges.Single().From);
            return Partial(1);
        }));

        await CheckDownloadAsync(new OllamaDownload(client, TimeSpan.FromMilliseconds(100)), [Slow, Fast]);
    }

    [Fact]
    public async Task InvalidMirrorHashFallsBackToTheNextMirror()
    {
        using var client = new HttpClient(new Handler(async (request, token) =>
        {
            if (request.RequestUri == Official) return new HttpResponseMessage(HttpStatusCode.ServiceUnavailable);
            if (request.Headers.Range is not null)
            {
                if (request.RequestUri == Slow) await Task.Delay(150, token);
                return Partial(0);
            }
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(request.RequestUri == Fast ? [0, 0, 0, 0] : Data)
            };
        }));

        await CheckDownloadAsync(new OllamaDownload(client), [Fast, Slow]);
    }

    [Fact]
    public async Task AFullDownloadMirrorRemainsAvailableWhenItIgnoresRange()
    {
        using var client = new HttpClient(new Handler((request, _) => Task.FromResult(request.RequestUri == Official
            ? new HttpResponseMessage(HttpStatusCode.ServiceUnavailable)
            : new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(Data) })));
        await CheckDownloadAsync(new OllamaDownload(client), [Fast]);
    }

    [Fact]
    public async Task ACorruptResumedPrefixRetriesTheSameSourceFromZero()
    {
        var officialRequests = 0;
        using var client = new HttpClient(new Handler((request, _) =>
        {
            if (request.RequestUri == Official && ++officialRequests == 1)
            {
                var incomplete = new ByteArrayContent([0]);
                incomplete.Headers.ContentLength = Data.Length;
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = incomplete });
            }
            if (request.Headers.Range is not null)
            {
                Assert.Equal(1L, request.Headers.Range.Ranges.Single().From);
                return Task.FromResult(Partial(1));
            }
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(Data) });
        }));
        await CheckDownloadAsync(new OllamaDownload(client), []);
        Assert.Equal(3, officialRequests);
    }

    private static async Task CheckDownloadAsync(OllamaDownload download, Uri[] mirrors)
    {
        var path = Path.GetTempFileName();
        var token = TestContext.Current.CancellationToken;
        try
        {
            await download.FetchAsync(Official, mirrors, path, Digest, Data.Length, "测试文件",
                new Progress<string>(), token);
            Assert.Equal(Data, await File.ReadAllBytesAsync(path, token));
        }
        finally
        {
            File.Delete(path);
        }
    }

    private static HttpResponseMessage Partial(int offset)
    {
        var response = new HttpResponseMessage(HttpStatusCode.PartialContent)
        {
            Content = new ByteArrayContent(Data[offset..])
        };
        response.Content.Headers.ContentRange = new ContentRangeHeaderValue(offset, Data.Length - 1, Data.Length);
        return response;
    }

    private sealed class Handler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> send)
        : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token) =>
            send(request, token);
    }

    private sealed class StalledStream() : MemoryStream(Data[..1])
    {
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            if (Position == Length) await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            return await base.ReadAsync(buffer, cancellationToken);
        }
    }
}

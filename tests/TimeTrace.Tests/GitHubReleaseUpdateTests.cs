using System.Net;
using System.Net.Http;
using System.Text;
using TimeTrace.Desktop;
using Xunit;

namespace TimeTrace.Tests;

public sealed class GitHubReleaseUpdateTests
{
    [Fact]
    public void OfficialUpdatesOpenTheTimeTraceWebsite()
    {
        var release = new AvailableRelease(new Version(1, 1, 0), new Uri("https://github.com/example/TimeTrace/releases/tag/v1.1.0"), "");
        Assert.Equal("https://timetrace.puearill.top/#updates",
            GitHubReleaseUpdates.UpdateDestination("nixaveq141-ai/TimeTrace", release).AbsoluteUri);
        Assert.Equal(release.Page, GitHubReleaseUpdates.UpdateDestination("example/TimeTrace", release));
    }
    [Theory]
    [InlineData("v0.2.0", "0.2.0")]
    [InlineData("0.2.0", "0.2.0")]
    [InlineData("v0.1.1", null)]
    [InlineData("v0.1.0", null)]
    public async Task FindsOnlyNewerStableVersions(string tag, string? expected)
    {
        using var handler = new ReleaseHandler(tag);
        using var client = new HttpClient(handler);
        var release = await GitHubReleaseUpdates.CheckAsync(client, "demo/TimeTrace", new Version(0, 1, 1, 0));
        Assert.Equal(expected, release?.Version.ToString());
        if (expected is not null)
        {
            Assert.Equal($"https://github.com/demo/TimeTrace/releases/tag/{tag}", release!.Page.AbsoluteUri);
            Assert.Equal("修复历史记录\n- 改善导出", release.Notes);
        }
    }

    [Theory]
    [InlineData("v0.2.0", false, false)]
    [InlineData("v0.2.0", true, true)]
    [InlineData("v0.2.0-rc.1", true, false)]
    public async Task RejectsMissingInstallersAndPreviewReleases(string tag, bool installer, bool prerelease)
    {
        using var handler = new ReleaseHandler(tag, installer, prerelease);
        using var client = new HttpClient(handler);
        await Assert.ThrowsAsync<InvalidDataException>(
            () => GitHubReleaseUpdates.CheckAsync(client, "demo/TimeTrace", new Version(0, 1, 1, 0)));
    }

    [Theory]
    [InlineData(null, false)]
    [InlineData("https://github.com/demo/TimeTrace", false)]
    [InlineData("demo/..", false)]
    [InlineData("demo/TimeTrace", true)]
    public void AcceptsOnlyRepositorySlugs(string? input, bool expected) =>
        Assert.Equal(expected, GitHubReleaseUpdates.IsRepository(input));

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(4)]
    public async Task TriesWebsiteThenGitHubThenMirrors(int workingSource)
    {
        string[] hosts = ["timetrace.puearill.top", "api.github.com", "cdn.jsdelivr.net", "fastly.jsdelivr.net", "gcore.jsdelivr.net"];
        using var handler = new FallbackHandler(workingSource);
        using var client = new HttpClient(handler);
        var release = await GitHubReleaseUpdates.CheckAsync(client, "nixaveq141-ai/TimeTrace", new Version(0, 1, 2, 0));

        Assert.Equal(hosts.Take(workingSource + 1), handler.RequestedHosts);
        Assert.Equal("镜像更新说明", release?.Notes);
        Assert.Equal("https://github.com/nixaveq141-ai/TimeTrace/releases/tag/v0.1.3", release?.Page.AbsoluteUri);
    }

    [Theory]
    [InlineData(404, null)]
    [InlineData(200, """{"tag_name":"v1.1.0","assets":[]}""")]
    public async Task InvalidPrimaryFallsBackToAMirror(int status, string? payload)
    {
        using var client = new HttpClient(new UpdateHandler(request => request.Host switch
        {
            "timetrace.puearill.top" => Json(200, """{"tag_name":"v1.0.0"}"""),
            "api.github.com" => Json(status, payload),
            _ => Json(200, """{"tag_name":"v1.1.0","assets":[{"name":"TimeTrace-1.1.0-win-x64-Setup.exe","state":"uploaded"}]}""")
        }));
        var release = await GitHubReleaseUpdates.CheckAsync(client, "nixaveq141-ai/TimeTrace", new Version(1, 0, 0));
        Assert.Equal(new Version(1, 1, 0), release?.Version);
    }

    [Fact]
    public async Task StaleWebsiteAndUnreachablePrimaryCannotConfirmLatestVersion()
    {
        using var client = new HttpClient(new UpdateHandler(request => request.Host == "timetrace.puearill.top"
            ? Json(200, """{"tag_name":"v1.0.0"}""") : Json(503, null)));
        await Assert.ThrowsAsync<HttpRequestException>(() =>
            GitHubReleaseUpdates.CheckAsync(client, "nixaveq141-ai/TimeTrace", new Version(1, 0, 0)));
    }

    private static HttpResponseMessage Json(int status, string? payload) => new((HttpStatusCode)status)
    {
        Content = new StringContent(payload ?? "", Encoding.UTF8, "application/json")
    };

    private sealed class UpdateHandler(Func<Uri, HttpResponseMessage> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(respond(request.RequestUri!));
    }

    private sealed class FallbackHandler(int workingSource) : HttpMessageHandler
    {
        internal List<string> RequestedHosts { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var attempt = RequestedHosts.Count;
            RequestedHosts.Add(request.RequestUri!.Host);
            if (attempt != workingSource)
            {
                if (attempt == 0) throw new TaskCanceledException("Simulated timeout");
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.BadGateway));
            }
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("""
                    {"tag_name":"v0.1.3","body":"镜像更新说明","assets":[{"name":"TimeTrace-0.1.3-win-x64-Setup.exe","state":"uploaded"}]}
                    """, Encoding.UTF8, "application/json")
            });
        }
    }

    private sealed class ReleaseHandler(string tag, bool installer = true, bool prerelease = false) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Assert.Equal("https://api.github.com/repos/demo/TimeTrace/releases/latest", request.RequestUri!.AbsoluteUri);
            Assert.Equal("TimeTrace/0.1.1", request.Headers.UserAgent.ToString());
            var filename = installer ? $"TimeTrace-{tag.TrimStart('v')}-win-x64-Setup.exe" : "source.zip";
            var json = $$"""
                {"tag_name":"{{tag}}","body":"修复历史记录\n- 改善导出","prerelease":{{(prerelease ? "true" : "false")}},
                 "assets":[{"name":"{{filename}}","state":"uploaded","browser_download_url":"https://example.invalid/other.exe"}]}
                """;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(json, Encoding.UTF8, "application/json")
            });
        }
    }
}

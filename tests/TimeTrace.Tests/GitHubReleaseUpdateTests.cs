using System.Net;
using System.Net.Http;
using System.Text;
using TimeTrace.Desktop;
using Xunit;

namespace TimeTrace.Tests;

public sealed class GitHubReleaseUpdateTests
{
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

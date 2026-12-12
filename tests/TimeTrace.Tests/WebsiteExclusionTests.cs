using TimeTrace.Windows.Capture;
using Xunit;

namespace TimeTrace.Tests;

public sealed class WebsiteExclusionTests
{
    [Fact]
    public void NormalizesIdnRulesAndKeepsDomainBoundaries()
    {
        var rules = WebsiteExclusions.Parse([" Example.com. ", "example.COM", "例子.公司", "127.0.0.1"]);

        Assert.Equal(["example.com", "xn--fsqu00a.xn--55qx5d", "127.0.0.1"], rules);
        Assert.True(WebsiteExclusions.Matches("mail.example.com", rules[0]));
        Assert.True(WebsiteExclusions.Matches("example.com", rules[0]));
        Assert.False(WebsiteExclusions.Matches("badexample.com", rules[0]));
        Assert.False(WebsiteExclusions.Matches("example.com.invalid", rules[0]));
        Assert.False(WebsiteExclusions.Matches("domain.127.0.0.1", rules[2]));
    }

    [Theory]
    [InlineData("https://example.com")]
    [InlineData("example.com/path")]
    [InlineData("*.example.com")]
    public void RulesRequirePlainDomains(string input) =>
        Assert.Throws<ArgumentException>(() => WebsiteExclusions.Parse([input]));

    [Theory]
    [InlineData("https://example.com/private?a=1", "example.com")]
    [InlineData("127.0.0.1:49361/synthetic", "127.0.0.1")]
    [InlineData("chrome://settings", null)]
    [InlineData("typed search query", null)]
    public void BrowserAddressesUseOnlyTheHost(string input, string? host) =>
        Assert.Equal(host, WebsiteExclusions.FromBrowserAddress(input));
}

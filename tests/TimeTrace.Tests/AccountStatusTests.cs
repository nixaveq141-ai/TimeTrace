using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using TimeTrace.Desktop;
using Xunit;

namespace TimeTrace.Tests;

public sealed class AccountStatusTests
{
    private static readonly AccountSession Session = new("owner@example.test", "synthetic");

    [Theory]
    [InlineData(401, "Expired")]
    [InlineData(429, "RateLimited")]
    [InlineData(503, "ServiceUnavailable")]
    [InlineData(404, "ServiceUnavailable")]
    public async Task ASessionResponseDistinguishesAvailabilityAndExpiry(int status, string expected)
    {
        using var client = new HttpClient(new SessionHandler(_ =>
        {
            var response = new HttpResponseMessage((HttpStatusCode)status);
            if (status == 429) response.Headers.RetryAfter = new RetryConditionHeaderValue(TimeSpan.FromMinutes(2));
            return Task.FromResult(response);
        }));
        var state = await AccountSignInStore.VerifyAsync(Session, client, TestContext.Current.CancellationToken);
        Assert.Equal(expected, state.State.ToString());
        if (status == 429) Assert.True(state.RetryAt > DateTimeOffset.UtcNow.AddMinutes(1));
    }

    [Fact]
    public async Task TimeoutCanRecoverToAVerifiedSession()
    {
        var first = true;
        using var client = new HttpClient(new SessionHandler(_ =>
        {
            if (first)
            {
                first = false;
                throw new TaskCanceledException();
            }
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(Session.Email) });
        }));
        var token = TestContext.Current.CancellationToken;
        Assert.Equal(AccountConnectivity.Offline, (await AccountSignInStore.VerifyAsync(Session, client, token)).State);
        Assert.Equal(AccountConnectivity.Verified, (await AccountSignInStore.VerifyAsync(Session, client, token)).State);
    }

    private sealed class SessionHandler(Func<CancellationToken, Task<HttpResponseMessage>> send) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            send(cancellationToken);
    }
}

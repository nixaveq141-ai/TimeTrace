using System.ComponentModel;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Text;
using TimeTrace.Windows.Security;

namespace TimeTrace.Desktop;

internal enum AccountConnectivity { Verified, Offline, RateLimited, ServiceUnavailable, Expired }
internal readonly record struct AccountCheck(AccountConnectivity State, DateTimeOffset? RetryAt = null);

internal static class AccountSignInStore
{
    private const string CredentialId = "desktop-account-session";
    private static readonly WindowsCredentialStore Credentials = new();

    internal static void Save(AccountSession session) =>
        Credentials.Save(CredentialId, JsonSerializer.Serialize(session));

    internal static void Clear() => Credentials.Delete(CredentialId);

    internal static async Task<(AccountSession? Session, AccountCheck Check)> RestoreAsync()
    {
        AccountSession? session;
        try
        {
            var value = Credentials.Read(CredentialId);
            session = value is null ? null : JsonSerializer.Deserialize<AccountSession>(value);
        }
        catch (Exception error) when (error is Win32Exception or JsonException)
        {
            return default;
        }
        if (session is not { Token.Length: 64 } || !session.Token.All(Uri.IsHexDigit) ||
            string.IsNullOrWhiteSpace(session.Email)) return default;

        var check = await VerifyAsync(session);
        if (check.State != AccountConnectivity.Expired) return (session, check);
        try { Clear(); }
        catch (Win32Exception) { }
        return (null, check);
    }

    internal static async Task<AccountCheck> VerifyAsync(AccountSession session, HttpClient? client = null,
        CancellationToken cancellation = default)
    {
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
            timeout.CancelAfter(TimeSpan.FromSeconds(4));
            using var response = await SendAsync(session, "session", timeout.Token, client);
            if (response.StatusCode == HttpStatusCode.OK)
            {
                var bytes = new byte[1024];
                using var stream = await response.Content.ReadAsStreamAsync(timeout.Token);
                var count = await stream.ReadAtLeastAsync(bytes, bytes.Length, throwOnEndOfStream: false, timeout.Token);
                if (count < bytes.Length && string.Equals(Encoding.UTF8.GetString(bytes, 0, count),
                    session.Email, StringComparison.OrdinalIgnoreCase))
                    return new(AccountConnectivity.Verified);
            }
            return ClassifyFailure(response);
        }
        catch (Exception error) when (!cancellation.IsCancellationRequested &&
            error is HttpRequestException or OperationCanceledException)
        {
            System.Diagnostics.Debug.WriteLine(error.GetType().Name);
            return new(AccountConnectivity.Offline);
        }
    }

    internal static AccountCheck ClassifyFailure(HttpResponseMessage response) => response.StatusCode switch
    {
        HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden => new(AccountConnectivity.Expired),
        HttpStatusCode.TooManyRequests => new(AccountConnectivity.RateLimited,
            response.Headers.RetryAfter?.Date ?? DateTimeOffset.UtcNow + response.Headers.RetryAfter?.Delta),
        _ => new(AccountConnectivity.ServiceUnavailable)
    };

    internal static async Task RevokeAsync(AccountSession session, CancellationToken cancellation = default)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        timeout.CancelAfter(TimeSpan.FromSeconds(4));
        using var response = await SendAsync(session, "logout", timeout.Token);
        response.EnsureSuccessStatusCode();
    }

    private static async Task<HttpResponseMessage> SendAsync(AccountSession session, string route, CancellationToken token,
        HttpClient? client = null)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, new Uri(AccountSession.Server, route));
        request.Headers.Authorization = new("Bearer", session.Token);
        return await (client ?? AccountSession.Client).SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token);
    }
}

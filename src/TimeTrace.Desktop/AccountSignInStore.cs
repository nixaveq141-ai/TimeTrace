using System.ComponentModel;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using TimeTrace.Windows.Security;

namespace TimeTrace.Desktop;

internal static class AccountSignInStore
{
    private const string CredentialId = "desktop-account-session";
    private static readonly WindowsCredentialStore Credentials = new();

    internal static void Save(AccountSession session) =>
        Credentials.Save(CredentialId, JsonSerializer.Serialize(session));

    internal static void Clear() => Credentials.Delete(CredentialId);

    internal static async Task<AccountSession?> RestoreAsync()
    {
        AccountSession? session;
        try
        {
            var value = Credentials.Read(CredentialId);
            session = value is null ? null : JsonSerializer.Deserialize<AccountSession>(value);
        }
        catch (Exception error) when (error is Win32Exception or JsonException)
        {
            return null;
        }
        if (session is not { Token.Length: 64 } || !session.Token.All(Uri.IsHexDigit) ||
            string.IsNullOrWhiteSpace(session.Email)) return null;

        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(4));
            using var response = await SendAsync(session, "session", timeout.Token);
            if (response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
            {
                try { Clear(); }
                catch (Win32Exception) { }
                return null;
            }
        }
        catch (Exception error) when (error is HttpRequestException or OperationCanceledException)
        {
            // A previously signed-in device can open its local history while offline.
        }
        return session;
    }

    internal static async Task RevokeAsync(AccountSession session)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(4));
        using var response = await SendAsync(session, "logout", timeout.Token);
        response.EnsureSuccessStatusCode();
    }

    private static async Task<HttpResponseMessage> SendAsync(AccountSession session, string route, CancellationToken token)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, new Uri(AccountSession.Server, route));
        request.Headers.Authorization = new("Bearer", session.Token);
        return await AccountSession.Client.SendAsync(request, token);
    }
}

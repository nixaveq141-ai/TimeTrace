using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace TimeTrace.Desktop;

internal sealed record AvailableRelease(Version Version, Uri Page, string Notes);

internal static class GitHubReleaseUpdates
{
    private const string TimeTraceRepository = "nixaveq141-ai/TimeTrace";
    private static readonly TimeSpan SourceTimeout = TimeSpan.FromSeconds(4);
    internal static Uri UpdateDestination(string repository, AvailableRelease release) =>
        repository.Equals(TimeTraceRepository, StringComparison.OrdinalIgnoreCase)
            ? new Uri("https://timetrace.puearill.top/#updates")
            : release.Page;
    internal static bool IsRepository(string? value) =>
        value is { Length: <= 140 } && Regex.IsMatch(value, @"\A[A-Za-z0-9][A-Za-z0-9-]*/[A-Za-z0-9][A-Za-z0-9_.-]*\z");

    internal static async Task<AvailableRelease?> CheckAsync(HttpClient client, string repository, Version current)
    {
        if (!IsRepository(repository)) throw new ArgumentException("Expected a GitHub owner/repository.", nameof(repository));

        var primary = $"https://api.github.com/repos/{repository}/releases/latest";
        if (!repository.Equals(TimeTraceRepository, StringComparison.OrdinalIgnoreCase))
            return await ReadSourceAsync(client, repository, current, primary);

        var manifestPath = $"/gh/{TimeTraceRepository}@main/docs/homepage/update.json";
        string[] sources =
        [
            "https://timetrace.puearill.top/homepage/update.json",
            primary,
            "https://cdn.jsdelivr.net" + manifestPath,
            "https://fastly.jsdelivr.net" + manifestPath,
            "https://gcore.jsdelivr.net" + manifestPath
        ];
        Exception? lastFailure = null;
        foreach (var source in sources)
        {
            try
            {
                var update = await ReadSourceAsync(client, repository, current, source);
                if (update is not null || source == primary) return update;
            }
            catch (Exception error) when (error is HttpRequestException or OperationCanceledException or
                JsonException or IOException or InvalidDataException)
            {
                lastFailure = error;
            }
        }
        throw new HttpRequestException("The latest release could not be confirmed.", lastFailure);
    }

    private static async Task<AvailableRelease?> ReadSourceAsync(HttpClient client, string repository, Version current, string source)
    {
        using var timeout = new CancellationTokenSource(SourceTimeout);
        using var request = new HttpRequestMessage(HttpMethod.Get, source);
        request.Headers.UserAgent.ParseAdd($"TimeTrace/{current.ToString(3)}");
        request.Headers.Accept.ParseAdd("application/vnd.github+json");
        using var response = await client.SendAsync(request, timeout.Token);
        if (response.StatusCode == HttpStatusCode.NotFound)
            throw new InvalidDataException("No public stable release was found.");
        response.EnsureSuccessStatusCode();
        var release = await response.Content.ReadFromJsonAsync<Release>(cancellationToken: timeout.Token);
        if (release?.Tag is not { } tag || release.Draft || release.Prerelease ||
            !Regex.IsMatch(tag, @"\Av?(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)\z") ||
            !Version.TryParse(tag.TrimStart('v'), out var version))
            throw new InvalidDataException("Expected a stable release with a numeric version tag.");

        if (version <= new Version(current.Major, current.Minor, current.Build)) return null;
        var name = $"TimeTrace-{version.ToString(3)}-win-x64-Setup.exe";
        if (release.Assets?.Any(asset => asset is { State: "uploaded" } && asset.Name == name) != true)
            throw new InvalidDataException("The Windows x64 installer is not attached.");

        return new AvailableRelease(version, new Uri($"https://github.com/{repository}/releases/tag/{tag}"),
            release.Body?.Trim() ?? "");
    }

    private sealed record Release(
        [property: JsonPropertyName("tag_name")] string? Tag,
        string? Body,
        bool Draft,
        bool Prerelease,
        Asset[]? Assets);

    private sealed record Asset(string? Name, string? State);
}

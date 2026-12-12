using System.Globalization;
using System.Net;

namespace TimeTrace.Windows.Capture;

public static class WebsiteExclusions
{
    public static string[] Parse(IEnumerable<string> lines) =>
        lines.Select(line => line.Trim()).Where(line => line.Length > 0)
            .Select(line => NormalizeHost(line) ?? throw new ArgumentException("每行请输入一个有效域名或 IP 地址，例如 example.com。"))
            .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();

    internal static bool Matches(string host, string rule) =>
        host.Equals(rule, StringComparison.OrdinalIgnoreCase) ||
        (!IPAddress.TryParse(rule, out _) && host.EndsWith("." + rule, StringComparison.OrdinalIgnoreCase));

    internal static string? FromBrowserAddress(string address)
    {
        if (string.IsNullOrWhiteSpace(address) || address.Any(char.IsWhiteSpace)) return null;
        var candidate = address.Contains("://", StringComparison.Ordinal) ? address : "https://" + address;
        return Uri.TryCreate(candidate, UriKind.Absolute, out var uri) &&
               uri.Scheme is "http" or "https" && uri.UserInfo.Length == 0
            ? NormalizeHost(uri.Host) : null;
    }

    private static string? NormalizeHost(string value)
    {
        var host = value.TrimEnd('.');
        var ip = host.StartsWith('[') && host.EndsWith(']') ? host[1..^1] : host;
        if (IPAddress.TryParse(ip, out var address)) return address.ToString();
        if (host.Length == 0 || host.Any(ch => char.IsWhiteSpace(ch) || ch is '/' or '\\' or ':' or '@' or '?' or '#' or '*'))
            return null;
        try
        {
            var ascii = new IdnMapping { UseStd3AsciiRules = true }.GetAscii(host).TrimEnd('.').ToLowerInvariant();
            return Uri.CheckHostName(ascii) == UriHostNameType.Dns &&
                   (ascii.Contains('.') || ascii == "localhost") ? ascii : null;
        }
        catch (ArgumentException) { return null; }
    }
}

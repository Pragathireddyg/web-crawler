namespace Crawler.Domain;

/// <summary>
/// Turns raw hrefs into canonical absolute URLs so the same page is only processed once per job.
/// Rules: resolve relative to the base URL, keep only http/https, drop the fragment,
/// lower-case scheme and host (IDN -> punycode), drop default ports, resolve dot segments, use "/" for an empty path.
/// Path case, trailing slashes and query order are kept. URLs with embedded credentials (user:pass@host) are rejected.
/// </summary>
public static class UrlNormalizer
{
    public const int MaxUrlLength = 2048;

    public static bool TryNormalize(string? raw, Uri? baseUri, out Uri normalized)
    {
        normalized = null!;
        if (string.IsNullOrWhiteSpace(raw))
        {
            return false;
        }

        var candidate = raw.Trim();
        if (candidate.StartsWith('#'))
        {
            // Pure in-page anchor: points at the page itself, not a new link.
            return false;
        }

        if (!TryResolve(candidate, baseUri, out var absolute))
        {
            return false;
        }

        if (absolute.Scheme != Uri.UriSchemeHttp && absolute.Scheme != Uri.UriSchemeHttps)
        {
            return false; // mailto:, tel:, javascript:, ftp:, data: ...
        }

        if (!string.IsNullOrEmpty(absolute.UserInfo) || string.IsNullOrEmpty(absolute.Host))
        {
            return false; // credential-bearing or host-less URLs are never crawled
        }

        var builder = new UriBuilder(absolute)
        {
            Fragment = string.Empty,
            Scheme = absolute.Scheme.ToLowerInvariant(),
            Host = absolute.IdnHost.ToLowerInvariant()
        };

        if (absolute.IsDefaultPort)
        {
            builder.Port = -1;
        }

        if (string.IsNullOrEmpty(builder.Path))
        {
            builder.Path = "/";
        }

        var result = builder.Uri;
        if (result.AbsoluteUri.Length > MaxUrlLength)
        {
            return false;
        }

        normalized = result;
        return true;
    }

    public static string? Normalize(string? raw, Uri? baseUri = null) =>
        TryNormalize(raw, baseUri, out var uri) ? uri.AbsoluteUri : null;

    private static bool TryResolve(string candidate, Uri? baseUri, out Uri absolute)
    {
        // Uri.TryCreate treats "/path" as an absolute file URI on Unix, so only accept
        // an absolute parse when it carries a real scheme separator.
        if (candidate.Contains(':') && Uri.TryCreate(candidate, UriKind.Absolute, out absolute!)
            && !absolute.IsFile)
        {
            return true;
        }

        if (baseUri is not null && Uri.TryCreate(baseUri, candidate, out absolute!))
        {
            return true;
        }

        absolute = null!;
        return false;
    }
}

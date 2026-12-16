namespace Crawler.Domain;

/// <summary>
/// Decides whether a URL stays within the job's starting domain.
/// Assumption: "example.com" and "www.example.com" are treated as the same site, because most
/// sites redirect between the two and treating them as different would make the ratio meaningless.
/// Other sub-domains (blog.example.com) count as external.
/// </summary>
public static class DomainMatcher
{
    public static bool IsSameDomain(Uri url, string startingHost) =>
        string.Equals(StripWww(url.Host), StripWww(startingHost), StringComparison.OrdinalIgnoreCase);

    public static string StripWww(string host)
    {
        var lower = host.ToLowerInvariant();
        return lower.StartsWith("www.", StringComparison.Ordinal) ? lower[4..] : lower;
    }
}

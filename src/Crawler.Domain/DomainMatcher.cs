namespace Crawler.Domain;

/// <summary>Compare the normalized host of the start URL, including all subdomain labels.</summary>
public static class DomainMatcher
{
    public static bool IsSameDomain(Uri url, string startingHost) =>
        string.Equals(url.IdnHost, startingHost, StringComparison.OrdinalIgnoreCase);
}

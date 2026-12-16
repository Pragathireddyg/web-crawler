namespace Crawler.Domain;

public sealed record DiscoveredLink(string Url, bool IsInternal);

public sealed record PageLinkAnalysis(IReadOnlyList<DiscoveredLink> Links, double DomainLinkRatio)
{
    /// <summary>Safety cap on distinct links kept per page (protects the DB from pathological pages).</summary>
    public const int MaxLinksPerPage = 5000;

    public int InternalCount => Links.Count(l => l.IsInternal);

    /// <summary>
    /// Normalises raw hrefs, drops non-http(s) and fragment-only links, de-duplicates them
    /// (a page linking to the same URL twice counts once) and computes the Domain Link Ratio.
    /// </summary>
    public static PageLinkAnalysis Analyze(IEnumerable<string> rawHrefs, Uri pageUri, string startingHost)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var links = new List<DiscoveredLink>();

        foreach (var href in rawHrefs)
        {
            if (!UrlNormalizer.TryNormalize(href, pageUri, out var normalized) || !seen.Add(normalized.AbsoluteUri))
            {
                continue;
            }

            links.Add(new DiscoveredLink(normalized.AbsoluteUri, DomainMatcher.IsSameDomain(normalized, startingHost)));
            if (links.Count == MaxLinksPerPage)
            {
                break;
            }
        }

        var ratio = DomainLinkRatioCalculator.Calculate(links.Count(l => l.IsInternal), links.Count);
        return new PageLinkAnalysis(links, ratio);
    }
}

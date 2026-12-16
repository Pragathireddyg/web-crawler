namespace Crawler.Domain;

public static class DomainLinkRatioCalculator
{
    /// <summary>
    /// (# outgoing links within the starting domain) / (total # outgoing links). 0 when there are no links.
    /// </summary>
    public static double Calculate(int internalLinks, int totalLinks)
    {
        if (totalLinks <= 0)
        {
            return 0d;
        }

        if (internalLinks < 0 || internalLinks > totalLinks)
        {
            throw new ArgumentOutOfRangeException(nameof(internalLinks), "Internal links must be between 0 and the total.");
        }

        return Math.Round((double)internalLinks / totalLinks, 4);
    }
}

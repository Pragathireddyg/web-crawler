namespace Crawler.Application;

public sealed class CrawlOptions
{
    public const string SectionName = "Crawl";

    public int DefaultMaxDepth { get; set; } = 2;
    public int MaxAllowedDepth { get; set; } = 5;
    /// <summary>Safety limit: never claim more than this many pages for one job.</summary>
    public int MaxPagesPerJob { get; set; } = 200;
}

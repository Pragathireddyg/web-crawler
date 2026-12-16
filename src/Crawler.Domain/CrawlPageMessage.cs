namespace Crawler.Domain;

/// <summary>
/// The single task message on the broker: "crawl this page of this job".
/// PageId refers to the crawl_pages row that was claimed when the URL was discovered,
/// which is what makes redelivery idempotent.
/// </summary>
public sealed record CrawlPageMessage(
    Guid MessageId,
    Guid JobId,
    long PageId,
    string Url,
    int Depth,
    string CorrelationId,
    DateTimeOffset CreatedAt)
{
    public const int SchemaVersion = 1;
}

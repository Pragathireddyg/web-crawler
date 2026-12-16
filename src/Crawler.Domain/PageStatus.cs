namespace Crawler.Domain;

/// <summary>Lifecycle of a single page inside a crawl job.</summary>
public enum PageStatus
{
    /// <summary>Discovered and claimed; a crawl task has been (or will be) published.</summary>
    Queued = 0,
    /// <summary>Fetched as HTML and its links were analysed.</summary>
    Completed = 1,
    /// <summary>Fetch failed after HTTP retries (e.g. 404, DNS error, timeout).</summary>
    Failed = 2,
    /// <summary>Fetched but not HTML (images, PDFs, ...). Not parsed.</summary>
    Skipped = 3
}

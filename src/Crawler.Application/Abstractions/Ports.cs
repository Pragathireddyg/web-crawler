using Crawler.Domain;

namespace Crawler.Application.Abstractions;

/// <summary>Persistence used by the API (job creation and read models).</summary>
public interface IJobRepository
{
    /// <summary>Creates the job and claims its root page in one transaction. Returns the root page id.</summary>
    Task<long> CreateJobAsync(NewJob job, CancellationToken ct);
    Task<JobSummary?> GetSummaryAsync(Guid jobId, CancellationToken ct);
    Task<IReadOnlyList<PageRow>> GetPagesAsync(Guid jobId, CancellationToken ct);
    Task<IReadOnlyList<LinkRow>?> GetPageLinksAsync(Guid jobId, long pageId, CancellationToken ct);
    Task<PagedResult<JobListItem>> ListJobsAsync(int page, int pageSize, CancellationToken ct);
    /// <summary>Moves a non-terminal job to Canceled. Returns false when the job is already terminal or missing.</summary>
    Task<bool> TryCancelAsync(Guid jobId, CancellationToken ct);
    Task FailJobAsync(Guid jobId, string reason, CancellationToken ct);
    /// <summary>Outbox: records that the broker confirmed the job's root task.</summary>
    Task MarkPublishedAsync(Guid jobId, CancellationToken ct);
}

/// <summary>Persistence used by the worker. Every write must be idempotent (at-least-once delivery).</summary>
public interface ICrawlStore
{
    Task<PageWorkItem?> GetWorkItemAsync(long pageId, CancellationToken ct);

    /// <summary>Pending -> Running (no-op when already running).</summary>
    Task MarkJobRunningAsync(Guid jobId, CancellationToken ct);

    /// <summary>
    /// Atomically: moves the page from Queued to its final status, stores its outgoing edges and claims
    /// child pages (bounded by the job's max-pages limit). Returns the newly claimed children, or an
    /// empty list when another delivery of the same task already completed the page.
    /// </summary>
    Task<PageCompletion> CompletePageAsync(PageOutcome outcome, IReadOnlyList<string> childCandidates, int childDepth, CancellationToken ct);

    /// <summary>Children of a page that are still Queued (used to re-publish after a crash between commit and publish).</summary>
    Task<IReadOnlyList<ClaimedPage>> GetQueuedChildrenAsync(long parentPageId, CancellationToken ct);

    /// <summary>Running -> Completed when no page of the job is still Queued.</summary>
    Task<bool> TryCompleteJobAsync(Guid jobId, CancellationToken ct);

    Task FailJobAsync(Guid jobId, string reason, CancellationToken ct);

    /// <summary>
    /// Queued -> Failed for a page whose task was dead-lettered, so the job can still finish.
    /// Returns false when the page was already processed (or no longer exists).
    /// </summary>
    Task<bool> FailQueuedPageAsync(long pageId, string error, CancellationToken ct);
}

public sealed record PageCompletion(bool Applied, IReadOnlyList<ClaimedPage> ClaimedChildren)
{
    public static readonly PageCompletion AlreadyProcessed = new(false, Array.Empty<ClaimedPage>());
}

public interface ICrawlTaskPublisher
{
    Task PublishAsync(IReadOnlyCollection<CrawlPageMessage> messages, CancellationToken ct);
}

/// <param name="SkipReason">Set when the response was fetched but deliberately not parsed (non-HTML, too large).</param>
public sealed record FetchResult(bool Success, bool IsHtml, int? StatusCode, Uri? FinalUri, string? ContentType, string? Html, string? Error, string? SkipReason = null)
{
    public static FetchResult Failure(string error, int? statusCode = null) => new(false, false, statusCode, null, null, null, error);

    public static FetchResult Skipped(string reason, int statusCode, Uri finalUri, string? contentType) =>
        new(true, false, statusCode, finalUri, contentType, null, null, reason);
}

public interface IPageFetcher
{
    Task<FetchResult> FetchAsync(Uri url, CancellationToken ct);
}

public sealed record ExtractedPage(string? Title, IReadOnlyList<string> Hrefs, Uri BaseUri);

public interface IHtmlLinkExtractor
{
    ExtractedPage Extract(string html, Uri pageUri);
}

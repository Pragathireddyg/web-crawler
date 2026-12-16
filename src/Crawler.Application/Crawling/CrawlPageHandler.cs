using Crawler.Application.Abstractions;
using Crawler.Domain;
using Microsoft.Extensions.Logging;

namespace Crawler.Application.Crawling;

/// <summary>
/// Processes one "crawl this page" task. Safe to run more than once for the same message:
/// the page row's Queued -> final transition is the idempotency guard, and every insert uses ON CONFLICT DO NOTHING.
/// Infrastructure exceptions (DB, broker) are allowed to bubble up so the consumer can retry / dead-letter the message.
/// </summary>
public sealed class CrawlPageHandler(
    ICrawlStore store,
    IPageFetcher fetcher,
    IHtmlLinkExtractor extractor,
    ICrawlTaskPublisher publisher,
    TimeProvider clock,
    ILogger<CrawlPageHandler> logger)
{
    public async Task HandleAsync(CrawlPageMessage message, CancellationToken ct)
    {
        var item = await store.GetWorkItemAsync(message.PageId, ct);
        if (item is null || item.JobId != message.JobId)
        {
            logger.LogWarning("Page {PageId} not found for job; acknowledging and dropping task", message.PageId);
            return;
        }

        if (item.JobStatus.IsTerminal())
        {
            logger.LogInformation("Job is {JobStatus}; skipping page {Url}", item.JobStatus, item.Url);
            return;
        }

        if (item.PageStatus != PageStatus.Queued)
        {
            await RecoverDuplicateDeliveryAsync(item, message.CorrelationId, ct);
            return;
        }

        await store.MarkJobRunningAsync(item.JobId, ct);

        var outcome = await CrawlAsync(item, ct);
        var childCandidates = SelectChildCandidates(item, outcome);
        var completion = await store.CompletePageAsync(outcome, childCandidates, item.Depth + 1, ct);

        if (!completion.Applied)
        {
            logger.LogInformation("Page {Url} was completed by a concurrent delivery", item.Url);
            return;
        }

        logger.LogInformation(
            "Crawled {Url} at depth {Depth}: {PageStatus}, {LinkCount} links, ratio {Ratio}, {ChildCount} new pages queued",
            item.Url, item.Depth, outcome.Status, outcome.Links?.Links.Count ?? 0, outcome.Links?.DomainLinkRatio, completion.ClaimedChildren.Count);

        await PublishChildrenAsync(item, completion.ClaimedChildren, message.CorrelationId, ct);

        if (item.Depth == 0 && outcome.Status == PageStatus.Failed)
        {
            await store.FailJobAsync(item.JobId, $"Start URL could not be fetched: {outcome.Error}", ct);
            return;
        }

        if (await store.TryCompleteJobAsync(item.JobId, ct))
        {
            logger.LogInformation("Crawl job completed");
        }
    }

    /// <summary>
    /// Called after a task was dead-lettered (non-transient error or retries exhausted). Without this the page would
    /// stay Queued forever and its job would never leave Running. The page is marked Failed with the reason, then the
    /// usual completion check runs; a dead-lettered start page fails the whole job.
    /// </summary>
    public async Task HandleDeadLetteredAsync(CrawlPageMessage message, string reason, CancellationToken ct)
    {
        var item = await store.GetWorkItemAsync(message.PageId, ct);
        if (item is null || item.JobId != message.JobId || item.JobStatus.IsTerminal())
        {
            return;
        }

        if (!await store.FailQueuedPageAsync(item.PageId, $"Task dead-lettered: {reason}", ct))
        {
            return; // already processed by another delivery
        }

        logger.LogWarning("Page {Url} marked Failed after its task was dead-lettered", item.Url);

        if (item.Depth == 0)
        {
            await store.FailJobAsync(item.JobId, $"Start URL could not be processed: {reason}", ct);
            return;
        }

        await store.TryCompleteJobAsync(item.JobId, ct);
    }

    private async Task<PageOutcome> CrawlAsync(PageWorkItem item, CancellationToken ct)
    {
        var fetch = await fetcher.FetchAsync(new Uri(item.Url), ct);
        if (!fetch.Success)
        {
            return new PageOutcome(item.PageId, item.JobId, PageStatus.Failed, fetch.StatusCode, fetch.ContentType, null, fetch.Error, null);
        }

        if (!fetch.IsHtml || fetch.Html is null)
        {
            return new PageOutcome(item.PageId, item.JobId, PageStatus.Skipped, fetch.StatusCode, fetch.ContentType, null, fetch.SkipReason ?? "Not an HTML page", null);
        }

        var extracted = extractor.Extract(fetch.Html, fetch.FinalUri ?? new Uri(item.Url));
        var analysis = PageLinkAnalysis.Analyze(extracted.Hrefs, extracted.BaseUri, item.StartingHost);
        return new PageOutcome(item.PageId, item.JobId, PageStatus.Completed, fetch.StatusCode, fetch.ContentType, extracted.Title, null, analysis);
    }

    /// <summary>Only links inside the starting domain are followed, and only while below max depth.</summary>
    private static IReadOnlyList<string> SelectChildCandidates(PageWorkItem item, PageOutcome outcome)
    {
        if (outcome.Links is null || item.Depth >= item.MaxDepth)
        {
            return Array.Empty<string>();
        }

        return outcome.Links.Links.Where(l => l.IsInternal).Select(l => l.Url).ToList();
    }

    /// <summary>
    /// The page was already processed: this is a redelivery. If the previous attempt crashed after committing
    /// but before publishing, its children are still Queued with no message in flight, so publish them again.
    /// Publishing duplicates is harmless because the children themselves are idempotent.
    /// </summary>
    private async Task RecoverDuplicateDeliveryAsync(PageWorkItem item, string correlationId, CancellationToken ct)
    {
        var queuedChildren = await store.GetQueuedChildrenAsync(item.PageId, ct);
        logger.LogInformation("Duplicate delivery for already processed page {Url}; re-publishing {Count} queued children",
            item.Url, queuedChildren.Count);

        await PublishChildrenAsync(item, queuedChildren, correlationId, ct);
        await store.TryCompleteJobAsync(item.JobId, ct);
    }

    private Task PublishChildrenAsync(PageWorkItem item, IReadOnlyList<ClaimedPage> children, string correlationId, CancellationToken ct)
    {
        if (children.Count == 0)
        {
            return Task.CompletedTask;
        }

        var now = clock.GetUtcNow();
        var messages = children
            .Select(c => new CrawlPageMessage(Guid.NewGuid(), item.JobId, c.PageId, c.Url, c.Depth, correlationId, now))
            .ToList();
        return publisher.PublishAsync(messages, ct);
    }
}

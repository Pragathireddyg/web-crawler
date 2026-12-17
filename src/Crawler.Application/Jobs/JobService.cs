using Crawler.Application.Abstractions;
using Crawler.Domain;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Crawler.Application.Jobs;

public sealed class JobService(
    IJobRepository repository,
    ICrawlTaskPublisher publisher,
    IOptions<CrawlOptions> options,
    TimeProvider clock,
    ILogger<JobService> logger)
{
    private readonly CrawlOptions _options = options.Value;

    public async Task<Guid> CreateJobAsync(string? url, int? maxDepth, string correlationId, CancellationToken ct)
    {
        var rootUrl = ValidateUrl(url);
        var depth = ValidateDepth(maxDepth);
        var jobId = Guid.NewGuid();

        using var scope = logger.BeginScope(new Dictionary<string, object> { ["JobId"] = jobId, ["CorrelationId"] = correlationId });

        var job = new NewJob(jobId, rootUrl.AbsoluteUri, rootUrl.IdnHost, depth, _options.MaxPagesPerJob, clock.GetUtcNow(), correlationId);
        var rootPageId = await repository.CreateJobAsync(job, ct);
        logger.LogInformation("Crawl job created for {Url} with max depth {MaxDepth}", rootUrl, depth);

        // Outbox pattern: the job row (published_at = NULL) is already the durable record of "must be published".
        // Try to publish right away for low latency; if the broker is down the API still accepts the job and
        // the JobOutboxPublisher background service publishes it once the broker is back.
        var message = new CrawlPageMessage(Guid.NewGuid(), jobId, rootPageId, rootUrl.AbsoluteUri, 0, correlationId, clock.GetUtcNow());
        try
        {
            await publisher.PublishAsync([message], ct);
            await repository.MarkPublishedAsync(jobId, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "Immediate publish failed; the outbox publisher will retry");
        }

        return jobId;
    }

    public Task<JobSummary?> GetSummaryAsync(Guid jobId, CancellationToken ct) => repository.GetSummaryAsync(jobId, ct);

    public async Task<PageTreeNode?> GetTreeAsync(Guid jobId, CancellationToken ct)
    {
        var pages = await repository.GetPagesAsync(jobId, ct);
        return PageTreeBuilder.Build(pages);
    }

    public Task<IReadOnlyList<LinkRow>?> GetPageLinksAsync(Guid jobId, long pageId, CancellationToken ct) =>
        repository.GetPageLinksAsync(jobId, pageId, ct);

    public Task<PagedResult<JobListItem>> ListJobsAsync(int page, int pageSize, CancellationToken ct)
    {
        page = Math.Max(1, page);
        pageSize = Math.Clamp(pageSize, 1, 100);
        return repository.ListJobsAsync(page, pageSize, ct);
    }

    public Task<bool> CancelAsync(Guid jobId, CancellationToken ct) => repository.TryCancelAsync(jobId, ct);

    private static Uri ValidateUrl(string? url)
    {
        if (string.IsNullOrWhiteSpace(url))
        {
            throw new JobValidationException("url is required.");
        }

        var trimmed = url.Trim();
        if (!trimmed.Contains("://", StringComparison.Ordinal))
        {
            trimmed = "https://" + trimmed; // be forgiving: "example.com" -> "https://example.com/"
        }

        if (!Uri.TryCreate(trimmed, UriKind.Absolute, out var parsed) || !UrlNormalizer.TryNormalize(parsed.AbsoluteUri, null, out var normalized))
        {
            throw new JobValidationException("url must be an absolute http or https URL.");
        }

        return normalized;
    }

    private int ValidateDepth(int? maxDepth)
    {
        var depth = maxDepth ?? _options.DefaultMaxDepth;
        if (depth < 0 || depth > _options.MaxAllowedDepth)
        {
            throw new JobValidationException($"maxDepth must be between 0 and {_options.MaxAllowedDepth}.");
        }

        return depth;
    }
}

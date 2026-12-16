using Crawler.Domain;

namespace Crawler.Application.Abstractions;

public sealed record NewJob(Guid JobId, string Url, string StartingHost, int MaxDepth, int MaxPages, DateTimeOffset CreatedAt, string CorrelationId);

public sealed record ClaimedPage(long PageId, string Url, int Depth);

public sealed record JobSummary(
    Guid JobId,
    string Url,
    JobStatus Status,
    int MaxDepth,
    int MaxPages,
    DateTimeOffset CreatedAt,
    DateTimeOffset? StartedAt,
    DateTimeOffset? CompletedAt,
    string? FailureReason,
    bool PageLimitReached,
    JobProgress Progress);

public sealed record JobProgress(int Discovered, int Queued, int Completed, int Failed, int Skipped)
{
    public int Processed => Completed + Failed + Skipped;
}

public sealed record JobListItem(
    Guid JobId,
    string Url,
    JobStatus Status,
    DateTimeOffset CreatedAt,
    DateTimeOffset? StartedAt,
    DateTimeOffset? CompletedAt,
    int PagesDiscovered);

public sealed record PagedResult<T>(IReadOnlyList<T> Items, int Page, int PageSize, long TotalCount);

public sealed record PageRow(
    long PageId,
    long? ParentPageId,
    string Url,
    int Depth,
    PageStatus Status,
    int? HttpStatus,
    string? Title,
    int OutgoingLinks,
    int InternalLinks,
    double? DomainLinkRatio,
    string? Error);

public sealed record LinkRow(string Url, bool IsInternal);

/// <summary>What the worker needs to know about a page before processing it.</summary>
public sealed record PageWorkItem(
    long PageId,
    Guid JobId,
    string Url,
    int Depth,
    PageStatus PageStatus,
    JobStatus JobStatus,
    string StartingHost,
    int MaxDepth);

public sealed record PageOutcome(
    long PageId,
    Guid JobId,
    PageStatus Status,
    int? HttpStatus,
    string? ContentType,
    string? Title,
    string? Error,
    PageLinkAnalysis? Links);

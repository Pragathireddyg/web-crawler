using Crawler.Application.Abstractions;
using Crawler.Domain;

namespace Crawler.Infrastructure.Persistence;

// Dapper DTOs. Npgsql returns timestamptz as UTC DateTime, so conversion to DateTimeOffset happens here.
internal sealed class JobSummaryRow
{
    public Guid Id { get; set; }
    public string Url { get; set; } = "";
    public short Status { get; set; }
    public int MaxDepth { get; set; }
    public int MaxPages { get; set; }
    public DateTime CreatedAt { get; set; }
    public DateTime? StartedAt { get; set; }
    public DateTime? CompletedAt { get; set; }
    public string? FailureReason { get; set; }
    public bool PageLimitReached { get; set; }
    public long Discovered { get; set; }
    public long Queued { get; set; }
    public long Completed { get; set; }
    public long Failed { get; set; }
    public long Skipped { get; set; }

    public JobSummary ToModel() => new(Id, Url, (JobStatus)Status, MaxDepth, MaxPages,
        Time.Utc(CreatedAt), Time.Utc(StartedAt), Time.Utc(CompletedAt), FailureReason, PageLimitReached,
        new JobProgress((int)Discovered, (int)Queued, (int)Completed, (int)Failed, (int)Skipped));
}

internal sealed class JobListRow
{
    public Guid Id { get; set; }
    public string Url { get; set; } = "";
    public short Status { get; set; }
    public DateTime CreatedAt { get; set; }
    public DateTime? StartedAt { get; set; }
    public DateTime? CompletedAt { get; set; }
    public long PagesDiscovered { get; set; }

    public JobListItem ToModel() => new(Id, Url, (JobStatus)Status, Time.Utc(CreatedAt), Time.Utc(StartedAt), Time.Utc(CompletedAt), (int)PagesDiscovered);
}

internal sealed class PageDbRow
{
    public long Id { get; set; }
    public long? ParentPageId { get; set; }
    public string Url { get; set; } = "";
    public int Depth { get; set; }
    public short Status { get; set; }
    public int? HttpStatus { get; set; }
    public string? Title { get; set; }
    public int OutgoingLinks { get; set; }
    public int InternalLinks { get; set; }
    public decimal? DomainLinkRatio { get; set; }
    public string? Error { get; set; }

    public PageRow ToModel() => new(Id, ParentPageId, Url, Depth, (PageStatus)Status, HttpStatus, Title,
        OutgoingLinks, InternalLinks, DomainLinkRatio is null ? null : (double)DomainLinkRatio.Value, Error);
}

internal sealed class WorkItemRow
{
    public long Id { get; set; }
    public Guid JobId { get; set; }
    public string Url { get; set; } = "";
    public int Depth { get; set; }
    public short Status { get; set; }
    public short JobStatus { get; set; }
    public string StartingHost { get; set; } = "";
    public int MaxDepth { get; set; }

    public PageWorkItem ToModel() => new(Id, JobId, Url, Depth, (PageStatus)Status, (JobStatus)JobStatus, StartingHost, MaxDepth);
}

internal sealed class ClaimedPageRow
{
    public long Id { get; set; }
    public string Url { get; set; } = "";
    public int Depth { get; set; }

    public ClaimedPage ToModel() => new(Id, Url, Depth);
}

internal static class Time
{
    public static DateTimeOffset Utc(DateTime value) => new(DateTime.SpecifyKind(value, DateTimeKind.Utc));
    public static DateTimeOffset? Utc(DateTime? value) => value is null ? null : Utc(value.Value);
}

using Crawler.Application.Abstractions;
using Crawler.Domain;
using Dapper;
using Npgsql;

namespace Crawler.Infrastructure.Persistence;

public sealed class PostgresJobRepository(NpgsqlDataSource dataSource) : IJobRepository
{
    private const string ProgressColumns = """
        count(*)                                  AS discovered,
        count(*) FILTER (WHERE p.status = 0)      AS queued,
        count(*) FILTER (WHERE p.status = 1)      AS completed,
        count(*) FILTER (WHERE p.status = 2)      AS failed,
        count(*) FILTER (WHERE p.status = 3)      AS skipped
        """;

    public async Task<long> CreateJobAsync(NewJob job, CancellationToken ct)
    {
        await using var connection = await dataSource.OpenConnectionAsync(ct);
        await using var tx = await connection.BeginTransactionAsync(ct);

        await connection.ExecuteAsync(new CommandDefinition("""
            INSERT INTO crawl_jobs (id, url, starting_host, max_depth, max_pages, status, created_at, correlation_id)
            VALUES (@JobId, @Url, @StartingHost, @MaxDepth, @MaxPages, @Status, @CreatedAt, @CorrelationId)
            """,
            new { job.JobId, job.Url, job.StartingHost, job.MaxDepth, job.MaxPages, Status = (short)JobStatus.Pending, job.CreatedAt, job.CorrelationId },
            tx, cancellationToken: ct));

        var rootPageId = await connection.ExecuteScalarAsync<long>(new CommandDefinition("""
            INSERT INTO crawl_pages (job_id, url, depth, parent_page_id, status, discovered_at)
            VALUES (@JobId, @Url, 0, NULL, @Status, @CreatedAt)
            RETURNING id
            """,
            new { job.JobId, job.Url, Status = (short)PageStatus.Queued, job.CreatedAt }, tx, cancellationToken: ct));

        await tx.CommitAsync(ct);
        return rootPageId;
    }

    public async Task<JobSummary?> GetSummaryAsync(Guid jobId, CancellationToken ct)
    {
        await using var connection = await dataSource.OpenConnectionAsync(ct);
        var row = await connection.QuerySingleOrDefaultAsync<JobSummaryRow>(new CommandDefinition($"""
            SELECT j.id, j.url, j.status, j.max_depth, j.max_pages, j.created_at, j.started_at, j.completed_at,
                   j.failure_reason, j.page_limit_reached, c.*
            FROM crawl_jobs j
            CROSS JOIN LATERAL (SELECT {ProgressColumns} FROM crawl_pages p WHERE p.job_id = j.id) c
            WHERE j.id = @jobId
            """, new { jobId }, cancellationToken: ct));
        return row?.ToModel();
    }

    public async Task<IReadOnlyList<PageRow>> GetPagesAsync(Guid jobId, CancellationToken ct)
    {
        await using var connection = await dataSource.OpenConnectionAsync(ct);
        var rows = await connection.QueryAsync<PageDbRow>(new CommandDefinition("""
            SELECT id, parent_page_id, url, depth, status, http_status, title, outgoing_links, internal_links, domain_link_ratio, error
            FROM crawl_pages
            WHERE job_id = @jobId
            ORDER BY id
            """, new { jobId }, cancellationToken: ct));
        return rows.Select(r => r.ToModel()).ToList();
    }

    public async Task<IReadOnlyList<LinkRow>?> GetPageLinksAsync(Guid jobId, long pageId, CancellationToken ct)
    {
        await using var connection = await dataSource.OpenConnectionAsync(ct);
        var exists = await connection.ExecuteScalarAsync<bool>(new CommandDefinition(
            "SELECT EXISTS (SELECT 1 FROM crawl_pages WHERE id = @pageId AND job_id = @jobId)", new { jobId, pageId }, cancellationToken: ct));
        if (!exists)
        {
            return null;
        }

        var rows = await connection.QueryAsync<(string Url, bool IsInternal)>(new CommandDefinition(
            "SELECT to_url, is_internal FROM crawl_edges WHERE from_page_id = @pageId ORDER BY is_internal DESC, to_url",
            new { pageId }, cancellationToken: ct));
        return rows.Select(r => new LinkRow(r.Url, r.IsInternal)).ToList();
    }

    public async Task<PagedResult<JobListItem>> ListJobsAsync(int page, int pageSize, CancellationToken ct)
    {
        await using var connection = await dataSource.OpenConnectionAsync(ct);
        var total = await connection.ExecuteScalarAsync<long>(new CommandDefinition("SELECT count(*) FROM crawl_jobs", cancellationToken: ct));
        var rows = await connection.QueryAsync<JobListRow>(new CommandDefinition("""
            SELECT j.id, j.url, j.status, j.created_at, j.started_at, j.completed_at,
                   (SELECT count(*) FROM crawl_pages p WHERE p.job_id = j.id) AS pages_discovered
            FROM crawl_jobs j
            ORDER BY j.created_at DESC, j.id DESC
            LIMIT @pageSize OFFSET @offset
            """, new { pageSize, offset = (page - 1) * pageSize }, cancellationToken: ct));
        return new PagedResult<JobListItem>(rows.Select(r => r.ToModel()).ToList(), page, pageSize, total);
    }

    public async Task<bool> TryCancelAsync(Guid jobId, CancellationToken ct)
    {
        await using var connection = await dataSource.OpenConnectionAsync(ct);
        var updated = await connection.ExecuteAsync(new CommandDefinition("""
            UPDATE crawl_jobs SET status = @Canceled, completed_at = now()
            WHERE id = @jobId AND status IN (@Pending, @Running)
            """,
            new { jobId, Canceled = (short)JobStatus.Canceled, Pending = (short)JobStatus.Pending, Running = (short)JobStatus.Running },
            cancellationToken: ct));
        return updated == 1;
    }

    public Task FailJobAsync(Guid jobId, string reason, CancellationToken ct) => JobCommands.FailJobAsync(dataSource, jobId, reason, ct);

    public async Task MarkPublishedAsync(Guid jobId, CancellationToken ct)
    {
        await using var connection = await dataSource.OpenConnectionAsync(ct);
        await connection.ExecuteAsync(new CommandDefinition(
            "UPDATE crawl_jobs SET published_at = now() WHERE id = @jobId AND published_at IS NULL", new { jobId }, cancellationToken: ct));
    }
}

internal static class JobCommands
{
    public static async Task FailJobAsync(NpgsqlDataSource dataSource, Guid jobId, string reason, CancellationToken ct)
    {
        await using var connection = await dataSource.OpenConnectionAsync(ct);
        await connection.ExecuteAsync(new CommandDefinition("""
            UPDATE crawl_jobs SET status = @Failed, failure_reason = @reason, completed_at = now()
            WHERE id = @jobId AND status IN (@Pending, @Running)
            """,
            new { jobId, reason, Failed = (short)JobStatus.Failed, Pending = (short)JobStatus.Pending, Running = (short)JobStatus.Running },
            cancellationToken: ct));
    }
}

using Crawler.Application.Abstractions;
using Crawler.Domain;
using Dapper;
using Npgsql;

namespace Crawler.Infrastructure.Persistence;

/// <summary>
/// Worker-side persistence. Idempotency rests on three database guarantees:
///  1. the page row moves Queued -> final status with a conditional UPDATE (only one delivery wins);
///  2. edges have PK (from_page_id, to_url) and are inserted with ON CONFLICT DO NOTHING;
///  3. pages have UNIQUE (job_id, url), so a URL is claimed at most once per job.
/// </summary>
public sealed class PostgresCrawlStore(NpgsqlDataSource dataSource) : ICrawlStore
{
    private static readonly short Queued = (short)PageStatus.Queued;

    public async Task<PageWorkItem?> GetWorkItemAsync(long pageId, CancellationToken ct)
    {
        await using var connection = await dataSource.OpenConnectionAsync(ct);
        var row = await connection.QuerySingleOrDefaultAsync<WorkItemRow>(new CommandDefinition("""
            SELECT p.id, p.job_id, p.url, p.depth, p.status, j.status AS job_status, j.starting_host, j.max_depth
            FROM crawl_pages p
            JOIN crawl_jobs j ON j.id = p.job_id
            WHERE p.id = @pageId
            """, new { pageId }, cancellationToken: ct));
        return row?.ToModel();
    }

    public async Task MarkJobRunningAsync(Guid jobId, CancellationToken ct)
    {
        await using var connection = await dataSource.OpenConnectionAsync(ct);
        await connection.ExecuteAsync(new CommandDefinition(
            "UPDATE crawl_jobs SET status = @Running, started_at = now() WHERE id = @jobId AND status = @Pending",
            new { jobId, Running = (short)JobStatus.Running, Pending = (short)JobStatus.Pending }, cancellationToken: ct));
    }

    public async Task<PageCompletion> CompletePageAsync(PageOutcome outcome, IReadOnlyList<string> childCandidates, int childDepth, CancellationToken ct)
    {
        await using var connection = await dataSource.OpenConnectionAsync(ct);
        await using var tx = await connection.BeginTransactionAsync(ct);

        // Only serialize the short commit phase, never an HTTP fetch. NO KEY UPDATE is
        // compatible with the KEY SHARE locks taken by the edge and page foreign keys.
        var job = await connection.QuerySingleOrDefaultAsync<(int MaxPages, int MaxDepth)>(new CommandDefinition("""
            SELECT max_pages, max_depth FROM crawl_jobs
            WHERE id = @JobId AND status = @Running FOR NO KEY UPDATE
            """, new { outcome.JobId, Running = (short)JobStatus.Running }, tx, cancellationToken: ct));

        if (job.MaxPages == 0 || !await TryFinalizePageAsync(connection, tx, outcome, ct))
        {
            await tx.RollbackAsync(ct);
            return PageCompletion.AlreadyProcessed;
        }

        if (outcome.Links is { Links.Count: > 0 } links)
        {
            await InsertEdgesAsync(connection, tx, outcome, links, ct);
        }

        if (childCandidates.Count > 0)
        {
            await ClaimChildrenAsync(connection, tx, outcome, childCandidates, childDepth, job.MaxPages, ct);
        }

        // Siblings finish in any order. Only the last one releases the entire next
        // depth, even if that sibling itself had no links or failed to load.
        var batch = childDepth <= job.MaxDepth
            ? await ReleaseNextDepthAsync(connection, tx, outcome, childDepth, ct)
            : Array.Empty<ClaimedPage>();

        await tx.CommitAsync(ct);
        return new PageCompletion(true, batch);
    }

    public async Task<IReadOnlyList<ClaimedPage>> GetPendingBatchAsync(long releasingPageId, CancellationToken ct)
    {
        await using var connection = await dataSource.OpenConnectionAsync(ct);
        var rows = await connection.QueryAsync<ClaimedPageRow>(new CommandDefinition(
            "SELECT id, url, depth FROM crawl_pages WHERE released_by = @releasingPageId AND status = @Queued ORDER BY id",
            new { releasingPageId, Queued }, cancellationToken: ct));
        return rows.Select(r => r.ToModel()).ToList();
    }

    public async Task<bool> TryCompleteJobAsync(Guid jobId, CancellationToken ct)
    {
        // Each worker commits its page before running this check, so the worker finishing the
        // last queued page always observes "nothing queued" and completes the job.
        await using var connection = await dataSource.OpenConnectionAsync(ct);
        var updated = await connection.ExecuteAsync(new CommandDefinition("""
            UPDATE crawl_jobs SET status = @Completed, completed_at = now()
            WHERE id = @jobId AND status = @Running
              AND NOT EXISTS (SELECT 1 FROM crawl_pages WHERE job_id = @jobId AND status = @Queued)
            """,
            new { jobId, Queued, Completed = (short)JobStatus.Completed, Running = (short)JobStatus.Running }, cancellationToken: ct));
        return updated == 1;
    }

    public Task FailJobAsync(Guid jobId, string reason, CancellationToken ct) => JobCommands.FailJobAsync(dataSource, jobId, reason, ct);

    private static async Task<IReadOnlyList<ClaimedPage>> ReleaseNextDepthAsync(
        NpgsqlConnection connection, NpgsqlTransaction tx, PageOutcome outcome, int childDepth, CancellationToken ct)
    {
        var rows = await connection.QueryAsync<ClaimedPageRow>(new CommandDefinition("""
            UPDATE crawl_pages SET released_by = @PageId
            WHERE job_id = @JobId AND depth = @childDepth AND status = @Queued AND released_by IS NULL
              AND NOT EXISTS (
                  SELECT 1 FROM crawl_pages pending
                  WHERE pending.job_id = @JobId AND pending.depth < @childDepth AND pending.status = @Queued
              )
            RETURNING id, url, depth
            """, new { outcome.JobId, outcome.PageId, childDepth, Queued }, tx, cancellationToken: ct));
        return rows.Select(r => r.ToModel()).ToList();
    }

    private static async Task<bool> TryFinalizePageAsync(NpgsqlConnection connection, NpgsqlTransaction tx, PageOutcome outcome, CancellationToken ct)
    {
        var updated = await connection.ExecuteAsync(new CommandDefinition("""
            UPDATE crawl_pages
            SET status = @Status, http_status = @HttpStatus, content_type = @ContentType, title = @Title, error = @Error,
                outgoing_links = @Outgoing, internal_links = @Internal, domain_link_ratio = @Ratio, crawled_at = now()
            WHERE id = @PageId AND status = @Queued
            """,
            new
            {
                outcome.PageId,
                Status = (short)outcome.Status,
                outcome.HttpStatus,
                ContentType = Truncate(outcome.ContentType, 200),
                Title = Truncate(outcome.Title, 500),
                Error = Truncate(outcome.Error, 1000),
                Outgoing = outcome.Links?.Links.Count ?? 0,
                Internal = outcome.Links?.InternalCount ?? 0,
                Ratio = outcome.Links?.DomainLinkRatio,
                Queued
            }, tx, cancellationToken: ct));
        return updated == 1;
    }

    private static Task InsertEdgesAsync(NpgsqlConnection connection, NpgsqlTransaction tx, PageOutcome outcome, PageLinkAnalysis links, CancellationToken ct) =>
        connection.ExecuteAsync(new CommandDefinition("""
            INSERT INTO crawl_edges (job_id, from_page_id, to_url, is_internal)
            SELECT @JobId, @PageId, t.url, t.is_internal
            FROM unnest(@Urls, @Internal) AS t(url, is_internal)
            ON CONFLICT (from_page_id, to_url) DO NOTHING
            """,
            new
            {
                outcome.JobId,
                outcome.PageId,
                Urls = links.Links.Select(l => l.Url).ToArray(),
                Internal = links.Links.Select(l => l.IsInternal).ToArray()
            }, tx, cancellationToken: ct));

    private static async Task ClaimChildrenAsync(
        NpgsqlConnection connection, NpgsqlTransaction tx, PageOutcome outcome, IReadOnlyList<string> candidates,
        int childDepth, int maxPages, CancellationToken ct)
    {
        var existing = await connection.ExecuteScalarAsync<long>(new CommandDefinition(
            "SELECT count(*) FROM crawl_pages WHERE job_id = @JobId", new { outcome.JobId }, tx, cancellationToken: ct));

        var newUrls = (await connection.QueryAsync<string>(new CommandDefinition("""
            SELECT c.url
            FROM unnest(@Urls) WITH ORDINALITY AS c(url, ord)
            WHERE NOT EXISTS (SELECT 1 FROM crawl_pages p WHERE p.job_id = @JobId AND p.url = c.url)
            ORDER BY c.ord
            """, new { outcome.JobId, Urls = candidates.ToArray() }, tx, cancellationToken: ct))).ToList();

        var remaining = (int)Math.Max(0, maxPages - existing);
        var toClaim = newUrls.Take(remaining).ToArray();

        if (toClaim.Length < newUrls.Count)
        {
            await connection.ExecuteAsync(new CommandDefinition(
                "UPDATE crawl_jobs SET page_limit_reached = true WHERE id = @JobId", new { outcome.JobId }, tx, cancellationToken: ct));
        }

        if (toClaim.Length == 0)
        {
            return;
        }

        await connection.ExecuteAsync(new CommandDefinition("""
            INSERT INTO crawl_pages (job_id, url, depth, parent_page_id, status, discovered_at)
            SELECT @JobId, u.url, @Depth, @ParentId, @Queued, now()
            FROM unnest(@Urls) AS u(url)
            ON CONFLICT (job_id, url) DO NOTHING
            """,
            new { outcome.JobId, Depth = childDepth, ParentId = outcome.PageId, Queued, Urls = toClaim }, tx, cancellationToken: ct));
    }

    private static string? Truncate(string? value, int max) =>
        value is null || value.Length <= max ? value : value[..max];
}

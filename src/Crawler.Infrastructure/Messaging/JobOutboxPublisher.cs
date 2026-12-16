using Crawler.Application.Abstractions;
using Crawler.Domain;
using Dapper;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Npgsql;

namespace Crawler.Infrastructure.Messaging;

/// <summary>
/// Outbox relay (runs in the API). Picks Pending jobs whose root task was never confirmed by the broker
/// (published_at IS NULL), publishes the task with publisher confirms and only then commits published_at.
/// FOR UPDATE SKIP LOCKED lets several API instances run this safely. A crash between the broker confirm and the
/// commit publishes the task twice, which the idempotent worker absorbs.
/// </summary>
public sealed class JobOutboxPublisher(
    NpgsqlDataSource dataSource,
    ICrawlTaskPublisher publisher,
    TimeProvider clock,
    ILogger<JobOutboxPublisher> logger) : BackgroundService
{
    private static readonly TimeSpan Interval = TimeSpan.FromSeconds(5);
    /// <summary>Gives the API's immediate publish a head start, so the relay rarely duplicates it.</summary>
    private static readonly TimeSpan GracePeriod = TimeSpan.FromSeconds(5);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(Interval, clock);
        do
        {
            try
            {
                while (await PublishBatchAsync(stoppingToken) > 0)
                {
                    // drain the backlog before sleeping
                }
            }
            catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
            {
                logger.LogWarning("Outbox relay could not publish pending jobs: {Error}", ex.Message);
            }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    public async Task<int> PublishBatchAsync(CancellationToken ct)
    {
        await using var connection = await dataSource.OpenConnectionAsync(ct);
        await using var tx = await connection.BeginTransactionAsync(ct);

        var pending = (await connection.QueryAsync<OutboxRow>(new CommandDefinition("""
            SELECT j.id AS job_id, p.id AS page_id, p.url, coalesce(j.correlation_id, j.id::text) AS correlation_id
            FROM crawl_jobs j
            JOIN crawl_pages p ON p.job_id = j.id AND p.parent_page_id IS NULL
            WHERE j.published_at IS NULL AND j.status = @Pending AND j.created_at < @cutoff
            ORDER BY j.created_at
            LIMIT 20
            FOR UPDATE OF j SKIP LOCKED
            """, new { Pending = (short)JobStatus.Pending, cutoff = clock.GetUtcNow() - GracePeriod }, tx, cancellationToken: ct))).ToList();

        if (pending.Count == 0)
        {
            return 0;
        }

        var now = clock.GetUtcNow();
        await publisher.PublishAsync(
            pending.Select(r => new CrawlPageMessage(Guid.NewGuid(), r.JobId, r.PageId, r.Url, 0, r.CorrelationId, now)).ToList(), ct);

        await connection.ExecuteAsync(new CommandDefinition(
            "UPDATE crawl_jobs SET published_at = now() WHERE id = ANY(@ids)", new { ids = pending.Select(r => r.JobId).ToArray() }, tx, cancellationToken: ct));
        await tx.CommitAsync(ct);

        logger.LogInformation("Outbox relay published {Count} pending job(s)", pending.Count);
        return pending.Count;
    }

    private sealed class OutboxRow
    {
        public Guid JobId { get; set; }
        public long PageId { get; set; }
        public string Url { get; set; } = "";
        public string CorrelationId { get; set; } = "";
    }
}

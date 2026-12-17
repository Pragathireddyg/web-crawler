using Crawler.Application;
using Crawler.Application.Abstractions;
using Crawler.Application.Crawling;
using Crawler.Application.Jobs;
using Crawler.Domain;
using Crawler.Infrastructure.Fetching;
using Crawler.Infrastructure.Messaging;
using Crawler.Infrastructure.Persistence;
using Dapper;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace Crawler.IntegrationTests;

/// <summary>
/// Runs the real pipeline (JobService -> CrawlPageHandler -> HttpPageFetcher -> AngleSharp -> PostgreSQL) against
/// local HTML fixtures. Only the broker is replaced by an in-memory queue, so delivery order/duplication is controllable.
/// </summary>
public sealed class CrawlPipelineTests(PostgresFixture db) : IClassFixture<PostgresFixture>
{
    private const string StartUrl = "http://site.test/";

    private readonly FixtureSiteHandler _site = new();
    private readonly InMemoryQueue _queue = new();

    [Fact]
    public async Task Crawls_fixture_site_and_builds_tree_with_domain_link_ratios()
    {
        var jobId = await CreateJobAsync(maxDepth: 2);

        await DrainAsync();

        var summary = (await Repository().GetSummaryAsync(jobId, default))!;
        Assert.Equal(JobStatus.Completed, summary.Status);
        Assert.NotNull(summary.StartedAt);
        Assert.NotNull(summary.CompletedAt);
        Assert.Equal(8, summary.Progress.Discovered);
        Assert.Equal(0, summary.Progress.Queued);
        Assert.Equal(1, summary.Progress.Failed);   // /missing.html -> 404
        Assert.Equal(1, summary.Progress.Skipped);  // /logo.png -> not HTML

        var pages = (await Repository().GetPagesAsync(jobId, default)).ToDictionary(p => p.Url);
        Assert.Equal(0.8, pages["http://site.test/"].DomainLinkRatio);                 // 4 of 5 unique http links internal
        Assert.Equal(5, pages["http://site.test/"].OutgoingLinks);
        Assert.Equal(0.5, pages["http://site.test/about.html"].DomainLinkRatio);       // 2 of 4
        Assert.Equal(1.0, pages["http://site.test/products/"].DomainLinkRatio);        // relative ./ and ../ links
        Assert.Equal(0.0, pages["http://site.test/team.html"].DomainLinkRatio);        // only mailto -> no links -> 0
        Assert.Equal(1.0, pages["http://site.test/products/item1.html"].DomainLinkRatio);
        Assert.Equal(PageStatus.Failed, pages["http://site.test/missing.html"].Status);
        Assert.Equal(404, pages["http://site.test/missing.html"].HttpStatus);
        Assert.Equal(PageStatus.Skipped, pages["http://site.test/logo.png"].Status);
        Assert.DoesNotContain("http://site.test/deep.html", pages.Keys);               // depth 3 > maxDepth 2
        Assert.Equal(2, pages["http://site.test/team.html"].Depth);

        // Each URL fetched exactly once even though /about.html and / are linked from several pages.
        Assert.All(_site.Requests, r => Assert.Equal(1, r.Value));

        var tree = (await Service().GetTreeAsync(jobId, default))!;
        Assert.Equal(StartUrl, tree.Url);
        Assert.Equal(4, tree.Children.Count); // about, products, missing, logo (external links are edges, not pages)
        var products = tree.Children.Single(c => c.Url.EndsWith("/products/"));
        Assert.Equal(["http://site.test/products/item1.html", "http://site.test/products/item2.html"], products.Children.Select(c => c.Url));

        var rootLinks = (await Repository().GetPageLinksAsync(jobId, tree.PageId, default))!;
        Assert.Contains(rootLinks, l => l is { Url: "https://external.example.org/page", IsInternal: false });
    }

    [Fact]
    public async Task Slow_shorter_path_wins_and_a_redelivery_recovers_the_entire_level()
    {
        _site.Pages["/"] = "<a href='/fast'>fast</a><a href='/slow'>slow</a>";
        _site.Pages["/fast"] = "<a href='/mid'>mid</a>";
        _site.Pages["/mid"] = _site.Pages["/slow"] = "<a href='/shared'>shared</a>";
        _site.Pages["/shared"] = "<a href='/last'>last</a>";
        _site.Pages["/last"] = "<p>Done</p>";
        var jobId = await CreateJobAsync(maxDepth: 3);
        await Handler().HandleAsync(_queue.Dequeue()!, default);
        var siblings = new[] { _queue.Dequeue()!, _queue.Dequeue()! }.ToDictionary(m => new Uri(m.Url).AbsolutePath);

        // Complete the longer branch first. It cannot advance until the slow sibling finishes.
        await Handler().HandleAsync(siblings["/fast"], default);
        Assert.Null(_queue.Dequeue());
        await Handler().HandleAsync(siblings["/slow"], default);

        // Simulate losing both publications after the SQL commit. Only the last sibling is redelivered.
        Assert.NotNull(_queue.Dequeue());
        Assert.NotNull(_queue.Dequeue());
        Assert.Null(_queue.Dequeue());
        await Handler().HandleAsync(siblings["/slow"], default);
        await DrainAsync();

        var pages = (await Repository().GetPagesAsync(jobId, default)).ToDictionary(p => new Uri(p.Url).AbsolutePath);
        Assert.Equal(6, pages.Count);
        Assert.Equal(2, pages["/shared"].Depth);
        Assert.Equal(pages["/slow"].PageId, pages["/shared"].ParentPageId);
        Assert.Equal(3, pages["/last"].Depth);
        Assert.All(_site.Requests.Values, count => Assert.Equal(1, count));
        Assert.Equal(JobStatus.Completed, (await Repository().GetSummaryAsync(jobId, default))!.Status);
    }

    [Theory]
    [InlineData(200, 73, false)]
    [InlineData(37, 37, true)]
    public async Task Parallel_siblings_release_one_batch_and_respect_the_page_budget(int cap, int expected, bool limited)
    {
        static string Links(string prefix) =>
            string.Concat(Enumerable.Range(1, 8).Select(i => $"<a href='{prefix}/{i}'>child</a>"));

        _site.Pages["/"] = Links("");
        for (int i = 1; i <= 8; i++)
        {
            _site.Pages[$"/{i}"] = Links($"/{i}");
            for (int j = 1; j <= 8; j++)
            {
                _site.Pages[$"/{i}/{j}"] = "<a href='/'>home</a>";
            }
        }

        var jobId = await CreateJobAsync(maxDepth: 2, maxPages: cap);
        await Handler().HandleAsync(_queue.Dequeue()!, default);
        var siblings = Enumerable.Range(1, 8).Select(_ => _queue.Dequeue()!).ToList();
        await Task.WhenAll(siblings.Select(m => Handler().HandleAsync(m, default)));

        var batch = new List<CrawlPageMessage>();
        while (_queue.Dequeue() is { } m)
        {
            batch.Add(m);
        }
        Assert.Equal(expected - 9, batch.Count);
        Assert.Equal(batch.Count, batch.Select(m => m.PageId).Distinct().Count());
        await Task.WhenAll(batch.Select(m => Handler().HandleAsync(m, default)));

        var result = (await Repository().GetSummaryAsync(jobId, default))!;
        Assert.Equal(JobStatus.Completed, result.Status);
        Assert.Equal(limited, result.PageLimitReached);
        Assert.Equal(expected, result.Progress.Completed);
        Assert.All(_site.Requests.Values, count => Assert.Equal(1, count));
    }

    [Fact]
    public async Task Last_sibling_dead_letter_still_releases_the_next_depth()
    {
        _site.Pages["/"] = "<a href='/ok'>ok</a><a href='/lost'>lost</a>";
        _site.Pages["/ok"] = "<a href='/leaf'>leaf</a>";
        _site.Pages["/leaf"] = "<p>Done</p>";
        var jobId = await CreateJobAsync(maxDepth: 2);
        await Handler().HandleAsync(_queue.Dequeue()!, default);
        var siblings = new[] { _queue.Dequeue()!, _queue.Dequeue()! }.ToDictionary(m => new Uri(m.Url).AbsolutePath);
        await Handler().HandleAsync(siblings["/ok"], default);
        await Handler().HandleDeadLetteredAsync(siblings["/lost"], "test failure", default);
        await DrainAsync();

        var result = (await Repository().GetSummaryAsync(jobId, default))!;
        Assert.Equal(JobStatus.Completed, result.Status);
        Assert.Equal(1, result.Progress.Failed);
        Assert.Equal(1, _site.Requests["/leaf"]);
    }

    [Fact]
    public async Task Redelivered_tasks_do_not_create_duplicate_pages_or_edges()
    {
        var jobId = await CreateJobAsync(maxDepth: 2);

        // Simulate at-least-once delivery: every message is delivered twice, the duplicate right after the original.
        await DrainAsync(deliveriesPerMessage: 2);

        var counts = await CountRowsAsync(jobId);
        Assert.Equal(8, counts.Pages);
        Assert.Equal(13, counts.Edges); // 5 + 4 + 3 + 1 outgoing links
        Assert.Equal(JobStatus.Completed, (await Repository().GetSummaryAsync(jobId, default))!.Status);
        Assert.All(_site.Requests, r => Assert.Equal(1, r.Value)); // duplicates short-circuit before fetching
    }

    [Fact]
    public async Task Concurrent_duplicate_deliveries_are_applied_once()
    {
        var jobId = await CreateJobAsync(maxDepth: 1);
        var root = _queue.Dequeue()!;

        await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => Handler().HandleAsync(root, default)));

        var counts = await CountRowsAsync(jobId);
        Assert.Equal(5, counts.Pages); // root + 4 internal children, each claimed once
        Assert.Equal(5, counts.Edges);
    }

    [Fact]
    public async Task Max_pages_limit_stops_claiming_new_pages()
    {
        var jobId = await CreateJobAsync(maxDepth: 2, maxPages: 3);

        await DrainAsync();

        var summary = (await Repository().GetSummaryAsync(jobId, default))!;
        Assert.Equal(3, summary.Progress.Discovered);
        Assert.True(summary.PageLimitReached);
        Assert.Equal(JobStatus.Completed, summary.Status);
    }

    [Fact]
    public async Task Canceled_job_stops_processing_remaining_tasks()
    {
        var jobId = await CreateJobAsync(maxDepth: 2);
        await Handler().HandleAsync(_queue.Dequeue()!, default); // root only

        Assert.True(await Repository().TryCancelAsync(jobId, default));
        await DrainAsync();

        var summary = (await Repository().GetSummaryAsync(jobId, default))!;
        Assert.Equal(JobStatus.Canceled, summary.Status);
        Assert.Equal(1, summary.Progress.Processed);
        Assert.Single(_site.Requests);
    }

    [Fact]
    public async Task Unreachable_start_url_fails_the_job()
    {
        var service = new JobService(Repository(), _queue, Options.Create(new CrawlOptions()), TimeProvider.System, NullLogger<JobService>.Instance);
        var jobId = await service.CreateJobAsync("http://site.test/does-not-exist", 2, "test", default);

        await DrainAsync();

        var summary = (await Repository().GetSummaryAsync(jobId, default))!;
        Assert.Equal(JobStatus.Failed, summary.Status);
        Assert.Contains("404", summary.FailureReason);
    }

    [Fact]
    public async Task Dead_lettered_child_task_does_not_leave_the_job_running()
    {
        var jobId = await CreateJobAsync(maxDepth: 1);
        await Handler().HandleAsync(_queue.Dequeue()!, default); // root claims its children

        // Simulate the first child's task ending up in the DLQ: it is never handled, only reported.
        var lost = _queue.Dequeue()!;
        await Handler().HandleDeadLetteredAsync(lost, "simulated poison", default);
        await DrainAsync();

        var summary = (await Repository().GetSummaryAsync(jobId, default))!;
        Assert.Equal(JobStatus.Completed, summary.Status);
        Assert.Equal(0, summary.Progress.Queued);
        var page = (await Repository().GetPagesAsync(jobId, default)).Single(p => p.PageId == lost.PageId);
        Assert.Equal(PageStatus.Failed, page.Status);
        Assert.Contains("dead-lettered", page.Error);
    }

    [Fact]
    public async Task Dead_lettered_start_task_fails_the_job()
    {
        var jobId = await CreateJobAsync(maxDepth: 1);

        await Handler().HandleDeadLetteredAsync(_queue.Dequeue()!, "simulated poison", default);

        var summary = (await Repository().GetSummaryAsync(jobId, default))!;
        Assert.Equal(JobStatus.Failed, summary.Status);
        Assert.Contains("simulated poison", summary.FailureReason);
    }

    [Fact]
    public async Task Bundled_sample_site_crawls_through_the_normal_pipeline()
    {
        var jobId = await Service().CreateJobAsync(SampleSiteFetcher.StartUrl, 2, "sample", default);
        var sampleHandler = new CrawlPageHandler(new PostgresCrawlStore(db.DataSource), new SampleSiteFetcher(null!),
            new AngleSharpLinkExtractor(), _queue, TimeProvider.System, NullLogger<CrawlPageHandler>.Instance);

        while (_queue.Dequeue() is { } message)
        {
            await sampleHandler.HandleAsync(message, default);
        }

        var summary = (await Repository().GetSummaryAsync(jobId, default))!;
        Assert.Equal(JobStatus.Completed, summary.Status);
        Assert.Equal(8, summary.Progress.Discovered);
        var root = (await Service().GetTreeAsync(jobId, default))!;
        Assert.Equal(0.8, root.DomainLinkRatio);
    }

    [Fact]
    public async Task Outbox_relay_publishes_jobs_the_broker_never_confirmed()
    {
        var brokerDown = new FailingPublisher();
        var service = new JobService(Repository(), brokerDown, Options.Create(new CrawlOptions()), TimeProvider.System, NullLogger<JobService>.Instance);
        var jobId = await service.CreateJobAsync(StartUrl, 1, "outbox", default);
        Assert.Equal(JobStatus.Pending, (await Repository().GetSummaryAsync(jobId, default))!.Status);

        // Broker is back; run the relay with a clock past the grace period.
        var relay = new JobOutboxPublisher(db.DataSource, _queue, new ShiftedClock(TimeSpan.FromMinutes(1)), NullLogger<JobOutboxPublisher>.Instance);
        Assert.True(await relay.PublishBatchAsync(default) >= 1);
        Assert.Equal(0, await relay.PublishBatchAsync(default)); // published_at committed -> not picked again

        await DrainAsync();
        Assert.Equal(JobStatus.Completed, (await Repository().GetSummaryAsync(jobId, default))!.Status);
    }

    private sealed class FailingPublisher : ICrawlTaskPublisher
    {
        public Task PublishAsync(IReadOnlyCollection<CrawlPageMessage> messages, CancellationToken ct) =>
            throw new TimeoutException("broker unavailable");
    }

    private sealed class ShiftedClock(TimeSpan offset) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => base.GetUtcNow() + offset;
    }

    private Task<Guid> CreateJobAsync(int maxDepth, int maxPages = 200) =>
        Service(maxPages).CreateJobAsync(StartUrl, maxDepth, "test-correlation", default);

    private async Task DrainAsync(int deliveriesPerMessage = 1)
    {
        while (_queue.Dequeue() is { } message)
        {
            for (var i = 0; i < deliveriesPerMessage; i++)
            {
                await Handler().HandleAsync(message, default);
            }
        }
    }

    private async Task<(long Pages, long Edges)> CountRowsAsync(Guid jobId)
    {
        await using var connection = await db.DataSource.OpenConnectionAsync();
        var pages = await connection.ExecuteScalarAsync<long>("SELECT count(*) FROM crawl_pages WHERE job_id = @jobId", new { jobId });
        var edges = await connection.ExecuteScalarAsync<long>("SELECT count(*) FROM crawl_edges WHERE job_id = @jobId", new { jobId });
        return (pages, edges);
    }

    private PostgresJobRepository Repository() => new(db.DataSource);

    private JobService Service(int maxPages = 200) =>
        new(Repository(), _queue, Options.Create(new CrawlOptions { MaxPagesPerJob = maxPages }), TimeProvider.System, NullLogger<JobService>.Instance);

    private CrawlPageHandler Handler() => new(
        new PostgresCrawlStore(db.DataSource),
        new HttpPageFetcher(new HttpClient(_site), Options.Create(new FetcherOptions()), NullLogger<HttpPageFetcher>.Instance),
        new AngleSharpLinkExtractor(),
        _queue,
        TimeProvider.System,
        NullLogger<CrawlPageHandler>.Instance);

    private sealed class InMemoryQueue : ICrawlTaskPublisher
    {
        private readonly Queue<CrawlPageMessage> _messages = new();
        private readonly object _lock = new();

        public Task PublishAsync(IReadOnlyCollection<CrawlPageMessage> messages, CancellationToken ct)
        {
            lock (_lock)
            {
                foreach (var m in messages)
                {
                    _messages.Enqueue(m);
                }
            }

            return Task.CompletedTask;
        }

        public CrawlPageMessage? Dequeue()
        {
            lock (_lock)
            {
                return _messages.TryDequeue(out var m) ? m : null;
            }
        }
    }
}

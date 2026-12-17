using Crawler.Application.Abstractions;
using Crawler.Application.Crawling;
using Crawler.Domain;
using Crawler.Infrastructure.Fetching;
using Microsoft.Extensions.Logging.Abstractions;

namespace Crawler.UnitTests;

public class CrawlPageHandlerTests
{
    private static readonly Guid JobId = Guid.NewGuid();

    private readonly FakeStore _store = new();
    private readonly FakeFetcher _fetcher = new();
    private readonly FakePublisher _publisher = new();

    private CrawlPageHandler CreateHandler() =>
        new(_store, _fetcher, new AngleSharpLinkExtractor(), _publisher, TimeProvider.System, NullLogger<CrawlPageHandler>.Instance);

    private static CrawlPageMessage Message(long pageId = 1, int depth = 0, string url = "https://example.com/") =>
        new(Guid.NewGuid(), JobId, pageId, url, depth, "corr", DateTimeOffset.UtcNow);

    [Fact]
    public async Task Crawls_page_claims_internal_children_and_publishes_them()
    {
        _store.Item = new PageWorkItem(1, JobId, "https://example.com/", 0, PageStatus.Queued, JobStatus.Pending, "example.com", 2);
        _fetcher.Html = """<a href="/a">a</a><a href="/b">b</a><a href="https://other.org/">x</a>""";

        await CreateHandler().HandleAsync(Message(), default);

        Assert.True(_store.MarkedRunning);
        var outcome = _store.Completed!;
        Assert.Equal(PageStatus.Completed, outcome.Status);
        Assert.Equal(0.6667d, outcome.Links!.DomainLinkRatio);
        Assert.Equal(["https://example.com/a", "https://example.com/b"], _store.Candidates);
        Assert.Equal(2, _publisher.Published.Count);
        Assert.All(_publisher.Published, m => Assert.Equal(1, m.Depth));
    }

    [Fact]
    public async Task Does_not_follow_links_at_max_depth()
    {
        _store.Item = new PageWorkItem(1, JobId, "https://example.com/deep", 2, PageStatus.Queued, JobStatus.Running, "example.com", 2);
        _fetcher.Html = """<a href="/a">a</a>""";

        await CreateHandler().HandleAsync(Message(depth: 2), default);

        Assert.Empty(_store.Candidates!);
        Assert.Single(_store.Completed!.Links!.Links); // the link is still recorded as an edge
        Assert.Empty(_publisher.Published);
    }

    [Fact]
    public async Task Duplicate_delivery_does_not_refetch_and_republishes_queued_children()
    {
        _store.Item = new PageWorkItem(1, JobId, "https://example.com/", 0, PageStatus.Completed, JobStatus.Running, "example.com", 2);
        _store.QueuedChildren = [new ClaimedPage(7, "https://example.com/a", 1)];

        await CreateHandler().HandleAsync(Message(), default);

        Assert.Equal(0, _fetcher.Calls);
        Assert.Null(_store.Completed);
        Assert.Equal(7, Assert.Single(_publisher.Published).PageId);
    }

    [Theory]
    [InlineData(JobStatus.Canceled)]
    [InlineData(JobStatus.Completed)]
    [InlineData(JobStatus.Failed)]
    public async Task Skips_tasks_of_finished_jobs(JobStatus status)
    {
        _store.Item = new PageWorkItem(1, JobId, "https://example.com/", 1, PageStatus.Queued, status, "example.com", 2);

        await CreateHandler().HandleAsync(Message(), default);

        Assert.Equal(0, _fetcher.Calls);
        Assert.Null(_store.Completed);
    }

    [Fact]
    public async Task Failing_root_page_fails_the_job()
    {
        _store.Item = new PageWorkItem(1, JobId, "https://example.com/", 0, PageStatus.Queued, JobStatus.Pending, "example.com", 2);
        _fetcher.Failure = "HTTP 404 Not Found";

        await CreateHandler().HandleAsync(Message(), default);

        Assert.Equal(PageStatus.Failed, _store.Completed!.Status);
        Assert.Contains("404", _store.FailureReason);
    }

    [Fact]
    public async Task Failing_child_page_does_not_fail_the_job()
    {
        _store.Item = new PageWorkItem(2, JobId, "https://example.com/x", 1, PageStatus.Queued, JobStatus.Running, "example.com", 2);
        _fetcher.Failure = "HTTP 500";

        await CreateHandler().HandleAsync(Message(2, 1), default);

        Assert.Equal(PageStatus.Failed, _store.Completed!.Status);
        Assert.Null(_store.FailureReason);
        Assert.True(_store.CompletionChecked);
    }

    [Fact]
    public async Task Dead_lettered_child_page_is_marked_failed_and_job_completion_is_checked()
    {
        _store.Item = new PageWorkItem(2, JobId, "https://example.com/x", 1, PageStatus.Queued, JobStatus.Running, "example.com", 2);

        await CreateHandler().HandleDeadLetteredAsync(Message(2, 1), "boom", default);

        Assert.Equal(2, _store.Completed!.PageId);
        Assert.Equal(PageStatus.Failed, _store.Completed.Status);
        Assert.Contains("boom", _store.Completed.Error);
        Assert.True(_store.CompletionChecked);
        Assert.Null(_store.FailureReason);
    }

    [Fact]
    public async Task Dead_lettered_start_page_fails_the_job()
    {
        _store.Item = new PageWorkItem(1, JobId, "https://example.com/", 0, PageStatus.Queued, JobStatus.Pending, "example.com", 2);

        await CreateHandler().HandleDeadLetteredAsync(Message(), "boom", default);

        Assert.Equal(1, _store.Completed!.PageId);
        Assert.Contains("boom", _store.FailureReason);
    }

    [Fact]
    public async Task Dead_letter_of_already_processed_page_changes_nothing()
    {
        _store.Item = new PageWorkItem(2, JobId, "https://example.com/x", 1, PageStatus.Completed, JobStatus.Running, "example.com", 2);
        await CreateHandler().HandleDeadLetteredAsync(Message(2, 1), "boom", default);

        Assert.Null(_store.Completed);
        Assert.False(_store.CompletionChecked);
        Assert.Empty(_publisher.Published);
    }

    [Fact]
    public async Task Dead_letter_does_not_overwrite_a_concurrent_success()
    {
        _store.Item = new PageWorkItem(2, JobId, "https://example.com/x", 1, PageStatus.Queued, JobStatus.Running, "example.com", 2);
        _store.ConcurrentCompletion = true;

        await CreateHandler().HandleDeadLetteredAsync(Message(2, 1), "boom", default);

        Assert.False(_store.CompletionChecked);
        Assert.Null(_store.FailureReason);
    }

    private sealed class FakeStore : ICrawlStore
    {
        public bool ConcurrentCompletion;
        public PageWorkItem? Item;
        public bool MarkedRunning;
        public PageOutcome? Completed;
        public IReadOnlyList<string>? Candidates;
        public IReadOnlyList<ClaimedPage> QueuedChildren = [];
        public string? FailureReason;
        public bool CompletionChecked;

        public Task<PageWorkItem?> GetWorkItemAsync(long pageId, CancellationToken ct) => Task.FromResult(Item);

        public Task MarkJobRunningAsync(Guid jobId, CancellationToken ct)
        {
            MarkedRunning = true;
            return Task.CompletedTask;
        }

        public Task<PageCompletion> CompletePageAsync(PageOutcome outcome, IReadOnlyList<string> childCandidates, int childDepth, CancellationToken ct)
        {
            if (ConcurrentCompletion)
            {
                return Task.FromResult(PageCompletion.AlreadyProcessed);
            }
            Completed = outcome;
            Candidates = childCandidates;
            var claimed = childCandidates.Select((u, i) => new ClaimedPage(100 + i, u, childDepth)).ToList();
            return Task.FromResult(new PageCompletion(true, claimed));
        }

        public Task<IReadOnlyList<ClaimedPage>> GetPendingBatchAsync(long releasingPageId, CancellationToken ct) => Task.FromResult(QueuedChildren);

        public Task<bool> TryCompleteJobAsync(Guid jobId, CancellationToken ct)
        {
            CompletionChecked = true;
            return Task.FromResult(false);
        }

        public Task FailJobAsync(Guid jobId, string reason, CancellationToken ct)
        {
            FailureReason = reason;
            return Task.CompletedTask;
        }
    }

    private sealed class FakeFetcher : IPageFetcher
    {
        public string Html = "<html></html>";
        public string? Failure;
        public int Calls;

        public Task<FetchResult> FetchAsync(Uri url, CancellationToken ct)
        {
            Calls++;
            return Task.FromResult(Failure is null
                ? new FetchResult(true, true, 200, url, "text/html", Html, null)
                : FetchResult.Failure(Failure, 404));
        }
    }

    private sealed class FakePublisher : ICrawlTaskPublisher
    {
        public List<CrawlPageMessage> Published { get; } = [];

        public Task PublishAsync(IReadOnlyCollection<CrawlPageMessage> messages, CancellationToken ct)
        {
            Published.AddRange(messages);
            return Task.CompletedTask;
        }
    }
}

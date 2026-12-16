using Crawler.Application;
using Crawler.Application.Abstractions;
using Crawler.Application.Jobs;
using Crawler.Domain;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace Crawler.UnitTests;

public class JobServiceTests
{
    private readonly FakeRepository _repository = new();
    private readonly FakePublisher _publisher = new();

    private JobService CreateService() =>
        new(_repository, _publisher, Options.Create(new CrawlOptions()), TimeProvider.System, NullLogger<JobService>.Instance);

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("ftp://example.com")]
    [InlineData("http://")]
    public async Task Rejects_invalid_urls(string? url) =>
        await Assert.ThrowsAsync<JobValidationException>(() => CreateService().CreateJobAsync(url, null, "c", default));

    [Theory]
    [InlineData(-1)]
    [InlineData(6)]
    public async Task Rejects_out_of_range_depth(int depth) =>
        await Assert.ThrowsAsync<JobValidationException>(() => CreateService().CreateJobAsync("https://example.com", depth, "c", default));

    [Fact]
    public async Task Creates_job_with_default_depth_and_publishes_root_task()
    {
        var jobId = await CreateService().CreateJobAsync("Example.com/start#x", null, "corr", default);

        var job = _repository.Created!;
        Assert.Equal(jobId, job.JobId);
        Assert.Equal("https://example.com/start", job.Url);
        Assert.Equal("example.com", job.StartingHost);
        Assert.Equal(2, job.MaxDepth);
        Assert.Equal(200, job.MaxPages);

        var message = Assert.Single(_publisher.Published);
        Assert.Equal(0, message.Depth);
        Assert.Equal(99, message.PageId);
        Assert.Equal("corr", message.CorrelationId);
    }

    [Fact]
    public async Task Marks_job_published_after_broker_confirms()
    {
        await CreateService().CreateJobAsync("https://example.com", 1, "c", default);
        Assert.True(_repository.Published);
    }

    [Fact]
    public async Task Accepts_job_and_leaves_it_to_the_outbox_when_the_broker_is_down()
    {
        _publisher.Throw = true;

        var jobId = await CreateService().CreateJobAsync("https://example.com", 1, "c", default);

        Assert.NotEqual(Guid.Empty, jobId);
        Assert.False(_repository.Published);       // published_at stays NULL -> outbox relay picks it up
        Assert.Null(_repository.FailureReason);    // the job is not failed
    }

    private sealed class FakeRepository : IJobRepository
    {
        public NewJob? Created;
        public string? FailureReason;
        public bool Published;

        public Task MarkPublishedAsync(Guid jobId, CancellationToken ct)
        {
            Published = true;
            return Task.CompletedTask;
        }

        public Task<long> CreateJobAsync(NewJob job, CancellationToken ct)
        {
            Created = job;
            return Task.FromResult(99L);
        }

        public Task FailJobAsync(Guid jobId, string reason, CancellationToken ct)
        {
            FailureReason = reason;
            return Task.CompletedTask;
        }

        public Task<JobSummary?> GetSummaryAsync(Guid jobId, CancellationToken ct) => throw new NotImplementedException();
        public Task<IReadOnlyList<PageRow>> GetPagesAsync(Guid jobId, CancellationToken ct) => throw new NotImplementedException();
        public Task<IReadOnlyList<LinkRow>?> GetPageLinksAsync(Guid jobId, long pageId, CancellationToken ct) => throw new NotImplementedException();
        public Task<PagedResult<JobListItem>> ListJobsAsync(int page, int pageSize, CancellationToken ct) => throw new NotImplementedException();
        public Task<bool> TryCancelAsync(Guid jobId, CancellationToken ct) => throw new NotImplementedException();
    }

    private sealed class FakePublisher : ICrawlTaskPublisher
    {
        public bool Throw;
        public List<CrawlPageMessage> Published { get; } = [];

        public Task PublishAsync(IReadOnlyCollection<CrawlPageMessage> messages, CancellationToken ct)
        {
            if (Throw)
            {
                throw new TimeoutException("broker down");
            }

            Published.AddRange(messages);
            return Task.CompletedTask;
        }
    }
}

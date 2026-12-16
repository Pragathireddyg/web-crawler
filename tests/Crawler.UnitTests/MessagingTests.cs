using System.Text;
using Crawler.Domain;
using Crawler.Infrastructure.Messaging;
using Npgsql;

namespace Crawler.UnitTests;

public class MessagingTests
{
    [Fact]
    public void Message_round_trips_through_json()
    {
        var message = new CrawlPageMessage(Guid.NewGuid(), Guid.NewGuid(), 42, "https://example.com/", 1, "corr-1", DateTimeOffset.UtcNow);
        var copy = MessageSerializer.Deserialize(MessageSerializer.Serialize(message));
        Assert.Equal(message, copy);
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("{}")]
    [InlineData("""{"jobId":"00000000-0000-0000-0000-000000000000","pageId":1,"url":"https://e.com"}""")]
    [InlineData("""{"jobId":"9b2f7c1e-1111-4444-8888-123456789abc","pageId":0,"url":"https://e.com"}""")]
    public void Malformed_messages_are_rejected_as_poison(string body) =>
        Assert.Throws<InvalidMessageException>(() => MessageSerializer.Deserialize(Encoding.UTF8.GetBytes(body)));

    [Fact]
    public void Infrastructure_failures_are_transient()
    {
        Assert.True(FailureClassifier.IsTransient(new TimeoutException()));
        Assert.True(FailureClassifier.IsTransient(new NpgsqlException("connection refused")));
        Assert.True(FailureClassifier.IsTransient(new InvalidOperationException("wrapper", new IOException())));
    }

    [Fact]
    public void Bugs_and_bad_data_are_not_transient()
    {
        Assert.False(FailureClassifier.IsTransient(new InvalidMessageException("bad")));
        Assert.False(FailureClassifier.IsTransient(new InvalidOperationException("bug")));
        Assert.False(FailureClassifier.IsTransient(new NullReferenceException()));
    }
}

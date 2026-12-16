using System.Text.Json;
using Crawler.Domain;

namespace Crawler.Infrastructure.Messaging;

public static class MessageSerializer
{
    public const string ContentType = "application/json";
    public static readonly string MessageType = $"crawl-page.v{CrawlPageMessage.SchemaVersion}";

    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web);

    public static byte[] Serialize(CrawlPageMessage message) => JsonSerializer.SerializeToUtf8Bytes(message, Options);

    /// <summary>Throws <see cref="InvalidMessageException"/> for anything that can never be processed.</summary>
    public static CrawlPageMessage Deserialize(ReadOnlySpan<byte> body)
    {
        CrawlPageMessage? message;
        try
        {
            message = JsonSerializer.Deserialize<CrawlPageMessage>(body, Options);
        }
        catch (JsonException ex)
        {
            throw new InvalidMessageException($"Body is not valid JSON: {ex.Message}");
        }

        if (message is null || message.JobId == Guid.Empty || message.PageId <= 0 || string.IsNullOrWhiteSpace(message.Url))
        {
            throw new InvalidMessageException("Message is missing jobId, pageId or url.");
        }

        return message;
    }
}

public sealed class InvalidMessageException(string message) : Exception(message);

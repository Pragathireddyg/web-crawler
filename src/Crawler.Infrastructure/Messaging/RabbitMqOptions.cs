namespace Crawler.Infrastructure.Messaging;

public sealed class RabbitMqOptions
{
    public const string SectionName = "RabbitMq";

    public string HostName { get; set; } = "localhost";
    public int Port { get; set; } = 5672;
    public string UserName { get; set; } = "crawler";
    public string Password { get; set; } = "crawler";
    public string VirtualHost { get; set; } = "/";

    /// <summary>Unacked messages per consumer channel.</summary>
    public ushort PrefetchCount { get; set; } = 8;
    /// <summary>How many messages the worker processes in parallel.</summary>
    public int ConsumerConcurrency { get; set; } = 4;
    /// <summary>Total delivery attempts for transient failures before the message goes to the DLQ.</summary>
    public int MaxDeliveryAttempts { get; set; } = 5;
    /// <summary>Delay before a failed message is redelivered (TTL of the retry queue).</summary>
    public int RetryDelayMs { get; set; } = 5000;
}

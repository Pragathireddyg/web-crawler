using RabbitMQ.Client;

namespace Crawler.Infrastructure.Messaging;

/// <summary>
///   crawler.tasks (direct) --page--> crawler.page-tasks            (work queue)
///   crawler.retry (direct) --page--> crawler.page-tasks.retry      (TTL = retry delay, dead-letters back to crawler.tasks)
///   crawler.dlx   (direct) --page--> crawler.page-tasks.dlq        (poison / exhausted messages, inspected by humans)
/// </summary>
public static class RabbitMqTopology
{
    public const string TasksExchange = "crawler.tasks";
    public const string RetryExchange = "crawler.retry";
    public const string DeadLetterExchange = "crawler.dlx";

    public const string PageTasksQueue = "crawler.page-tasks";
    public const string RetryQueue = "crawler.page-tasks.retry";
    public const string DeadLetterQueue = "crawler.page-tasks.dlq";

    public const string RoutingKey = "page";

    public const string AttemptHeader = "x-attempt";
    public const string ErrorHeader = "x-error";
    public const string ErrorTypeHeader = "x-error-type";
    public const string CorrelationHeader = "x-correlation-id";

    public static void Declare(IModel channel, RabbitMqOptions options)
    {
        channel.ExchangeDeclare(TasksExchange, ExchangeType.Direct, durable: true);
        channel.ExchangeDeclare(RetryExchange, ExchangeType.Direct, durable: true);
        channel.ExchangeDeclare(DeadLetterExchange, ExchangeType.Direct, durable: true);

        channel.QueueDeclare(PageTasksQueue, durable: true, exclusive: false, autoDelete: false, arguments: new Dictionary<string, object>
        {
            // A rejected (requeue=false) message also ends up in the DLQ.
            ["x-dead-letter-exchange"] = DeadLetterExchange
        });
        channel.QueueBind(PageTasksQueue, TasksExchange, RoutingKey);

        channel.QueueDeclare(RetryQueue, durable: true, exclusive: false, autoDelete: false, arguments: new Dictionary<string, object>
        {
            ["x-message-ttl"] = options.RetryDelayMs,
            ["x-dead-letter-exchange"] = TasksExchange,
            ["x-dead-letter-routing-key"] = RoutingKey
        });
        channel.QueueBind(RetryQueue, RetryExchange, RoutingKey);

        channel.QueueDeclare(DeadLetterQueue, durable: true, exclusive: false, autoDelete: false);
        channel.QueueBind(DeadLetterQueue, DeadLetterExchange, RoutingKey);
    }
}

using System.Text;
using Crawler.Application.Crawling;
using Crawler.Domain;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using RabbitMQ.Client;
using RabbitMQ.Client.Events;

namespace Crawler.Infrastructure.Messaging;

public sealed class ConsumerState
{
    public volatile bool IsConsuming;
}

/// <summary>
/// Consumes page tasks with manual acks (at-least-once). Outcome per delivery:
///  - success                         -> ack
///  - malformed / non-transient error -> copy to DLQ with error headers, ack
///  - transient error, attempts left  -> copy to retry queue (delayed redelivery) with attempt+1, ack
///  - transient error, no attempts    -> copy to DLQ, ack
/// The copy is confirmed by the broker before the original is acked, so a crash in between causes a
/// duplicate (handled by idempotency), never a lost message.
/// </summary>
public sealed class CrawlTaskConsumer(
    RabbitMqConnection connection,
    IServiceScopeFactory scopeFactory,
    ConsumerState state,
    IHostApplicationLifetime lifetime,
    ILogger<CrawlTaskConsumer> logger) : BackgroundService
{
    private readonly SemaphoreSlim _channelLock = new(1, 1);
    private IModel? _channel;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var conn = await connection.GetAsync(stoppingToken);
        _channel = conn.CreateModel();
        _channel.BasicQos(0, connection.Options.PrefetchCount, global: false);
        _channel.ConfirmSelect();

        var consumer = new AsyncEventingBasicConsumer(_channel);
        consumer.Received += (_, delivery) => OnReceivedAsync(delivery, stoppingToken);
        consumer.Shutdown += (_, args) =>
        {
            state.IsConsuming = false;
            logger.LogWarning("Consumer channel shut down: {Reason}", args.ReplyText);

            // Automatic recovery only restores channels lost with the connection. A channel closed on our side
            // (e.g. a publisher-confirm timeout in WaitForConfirmsOrDie) is never reopened, so the worker would sit
            // idle while looking alive. Exit instead and let the container restart policy start a fresh process.
            if (args.Initiator == ShutdownInitiator.Application && !stoppingToken.IsCancellationRequested)
            {
                logger.LogError("Consumer channel closed unexpectedly; stopping the worker so it can be restarted");
                lifetime.StopApplication();
            }

            return Task.CompletedTask;
        };
        consumer.Registered += (_, _) =>
        {
            state.IsConsuming = true;
            return Task.CompletedTask;
        };

        _channel.BasicConsume(RabbitMqTopology.PageTasksQueue, autoAck: false, consumer);
        state.IsConsuming = true;
        logger.LogInformation("Consuming {Queue} with concurrency {Concurrency}", RabbitMqTopology.PageTasksQueue, connection.Options.ConsumerConcurrency);

        try
        {
            await Task.Delay(Timeout.Infinite, stoppingToken);
        }
        catch (OperationCanceledException)
        {
            // shutting down
        }
    }

    private async Task OnReceivedAsync(BasicDeliverEventArgs delivery, CancellationToken stoppingToken)
    {
        var attempt = ReadAttempt(delivery.BasicProperties);
        CrawlPageMessage message;
        try
        {
            message = MessageSerializer.Deserialize(delivery.Body.Span);
        }
        catch (InvalidMessageException ex)
        {
            logger.LogError("Poison message {MessageId}: {Error}", delivery.BasicProperties?.MessageId, ex.Message);
            await ForwardAndAckAsync(delivery, RabbitMqTopology.DeadLetterExchange, attempt, ex);
            return;
        }

        using var scope = logger.BeginScope(new Dictionary<string, object>
        {
            ["JobId"] = message.JobId,
            ["PageId"] = message.PageId,
            ["CorrelationId"] = message.CorrelationId,
            ["MessageId"] = message.MessageId,
            ["Attempt"] = attempt
        });

        try
        {
            await using var serviceScope = scopeFactory.CreateAsyncScope();
            var handler = serviceScope.ServiceProvider.GetRequiredService<CrawlPageHandler>();
            await handler.HandleAsync(message, stoppingToken);
            await WithChannelAsync(ch => ch.BasicAck(delivery.DeliveryTag, multiple: false));
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Shutting down mid-task: give it back to the broker untouched.
            await WithChannelAsync(ch => ch.BasicNack(delivery.DeliveryTag, multiple: false, requeue: true));
        }
        catch (Exception ex)
        {
            var transient = FailureClassifier.IsTransient(ex);
            var maxAttempts = connection.Options.MaxDeliveryAttempts;
            if (transient && attempt < maxAttempts)
            {
                logger.LogWarning(ex, "Transient failure on attempt {Attempt}/{MaxAttempts}; scheduling retry", attempt, maxAttempts);
                await ForwardAndAckAsync(delivery, RabbitMqTopology.RetryExchange, attempt + 1, ex);
            }
            else
            {
                logger.LogError(ex, "Dead-lettering message after attempt {Attempt} (transient: {Transient})", attempt, transient);
                await ForwardAndAckAsync(delivery, RabbitMqTopology.DeadLetterExchange, attempt, ex);
                await RecordDeadLetterAsync(message, ex, stoppingToken);
            }
        }
    }

    /// <summary>
    /// Best effort: marks the page Failed so its job can still complete. If the database is the reason the task was
    /// dead-lettered this fails too; the page then stays Queued until the message is re-driven from the DLQ.
    /// </summary>
    private async Task RecordDeadLetterAsync(CrawlPageMessage message, Exception error, CancellationToken ct)
    {
        try
        {
            await using var serviceScope = scopeFactory.CreateAsyncScope();
            var handler = serviceScope.ServiceProvider.GetRequiredService<CrawlPageHandler>();
            await handler.HandleDeadLetteredAsync(message, Truncate(error.Message, 500), ct);
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            logger.LogWarning("Could not mark dead-lettered page {PageId} as Failed: {Error}", message.PageId, ex.Message);
        }
    }

    private Task ForwardAndAckAsync(BasicDeliverEventArgs delivery, string exchange, int attempt, Exception error) =>
        WithChannelAsync(ch =>
        {
            var props = ch.CreateBasicProperties();
            var source = delivery.BasicProperties;
            props.Persistent = true;
            props.ContentType = source?.ContentType ?? MessageSerializer.ContentType;
            props.Type = source?.Type;
            props.MessageId = source?.MessageId;
            props.CorrelationId = source?.CorrelationId;
            props.Headers = source?.Headers is null ? new Dictionary<string, object>() : new Dictionary<string, object>(source.Headers);
            props.Headers[RabbitMqTopology.AttemptHeader] = attempt;
            props.Headers[RabbitMqTopology.ErrorHeader] = Truncate(error.Message, 1000);
            props.Headers[RabbitMqTopology.ErrorTypeHeader] = error.GetType().FullName ?? "unknown";

            ch.BasicPublish(exchange, RabbitMqTopology.RoutingKey, mandatory: false, props, delivery.Body);
            ch.WaitForConfirmsOrDie(TimeSpan.FromSeconds(10));
            ch.BasicAck(delivery.DeliveryTag, multiple: false);
        });

    private async Task WithChannelAsync(Action<IModel> action)
    {
        await _channelLock.WaitAsync();
        try
        {
            action(_channel!);
        }
        finally
        {
            _channelLock.Release();
        }
    }

    private static int ReadAttempt(IBasicProperties? props)
    {
        if (props?.Headers is null || !props.Headers.TryGetValue(RabbitMqTopology.AttemptHeader, out var value))
        {
            return 1;
        }

        return value switch
        {
            int i => i,
            long l => (int)l,
            byte[] bytes when int.TryParse(Encoding.UTF8.GetString(bytes), out var parsed) => parsed,
            _ => 1
        };
    }

    private static string Truncate(string value, int max) => value.Length <= max ? value : value[..max];

    public override void Dispose()
    {
        _channel?.Dispose();
        _channelLock.Dispose();
        base.Dispose();
    }
}

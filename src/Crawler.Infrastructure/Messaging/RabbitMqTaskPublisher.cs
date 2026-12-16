using Crawler.Application.Abstractions;
using Crawler.Domain;
using RabbitMQ.Client;

namespace Crawler.Infrastructure.Messaging;

/// <summary>Publishes persistent messages with publisher confirms, so a successful return means the broker has them.</summary>
public sealed class RabbitMqTaskPublisher(RabbitMqConnection connection) : ICrawlTaskPublisher, IDisposable
{
    private readonly SemaphoreSlim _lock = new(1, 1); // IModel is not thread-safe
    private IModel? _channel;

    public async Task PublishAsync(IReadOnlyCollection<CrawlPageMessage> messages, CancellationToken ct)
    {
        if (messages.Count == 0)
        {
            return;
        }

        var conn = await connection.GetAsync(ct);
        await _lock.WaitAsync(ct);
        try
        {
            var channel = GetChannel(conn);
            foreach (var message in messages)
            {
                var props = channel.CreateBasicProperties();
                props.Persistent = true;
                props.ContentType = MessageSerializer.ContentType;
                props.Type = MessageSerializer.MessageType;
                props.MessageId = message.MessageId.ToString();
                props.CorrelationId = message.CorrelationId;
                props.Headers = new Dictionary<string, object>
                {
                    [RabbitMqTopology.AttemptHeader] = 1,
                    [RabbitMqTopology.CorrelationHeader] = message.CorrelationId
                };
                channel.BasicPublish(RabbitMqTopology.TasksExchange, RabbitMqTopology.RoutingKey, mandatory: false, props, MessageSerializer.Serialize(message));
            }

            channel.WaitForConfirmsOrDie(TimeSpan.FromSeconds(10));
        }
        catch
        {
            // Force a fresh channel next time; a failed confirm closes the channel anyway.
            _channel?.Dispose();
            _channel = null;
            throw;
        }
        finally
        {
            _lock.Release();
        }
    }

    private IModel GetChannel(IConnection conn)
    {
        if (_channel is { IsOpen: true })
        {
            return _channel;
        }

        _channel?.Dispose();
        _channel = conn.CreateModel();
        _channel.ConfirmSelect();
        return _channel;
    }

    public void Dispose()
    {
        _channel?.Dispose();
        _lock.Dispose();
    }
}

using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using RabbitMQ.Client;
using RabbitMQ.Client.Exceptions;

namespace Crawler.Infrastructure.Messaging;

/// <summary>One long-lived, auto-recovering connection per process. Channels are created per use-case.</summary>
public sealed class RabbitMqConnection(IOptions<RabbitMqOptions> options, ILogger<RabbitMqConnection> logger) : IDisposable
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private IConnection? _connection;

    public RabbitMqOptions Options => options.Value;

    public bool IsOpen => _connection?.IsOpen == true;

    public async Task<IConnection> GetAsync(CancellationToken ct)
    {
        if (_connection is not null)
        {
            return _connection;
        }

        await _gate.WaitAsync(ct);
        try
        {
            return _connection ??= await ConnectWithRetryAsync(ct);
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task<IConnection> ConnectWithRetryAsync(CancellationToken ct)
    {
        var o = options.Value;
        var factory = new ConnectionFactory
        {
            HostName = o.HostName,
            Port = o.Port,
            UserName = o.UserName,
            Password = o.Password,
            VirtualHost = o.VirtualHost,
            DispatchConsumersAsync = true,
            ConsumerDispatchConcurrency = Math.Max(1, o.ConsumerConcurrency),
            AutomaticRecoveryEnabled = true,
            TopologyRecoveryEnabled = true,
            NetworkRecoveryInterval = TimeSpan.FromSeconds(5),
            ClientProvidedName = AppDomain.CurrentDomain.FriendlyName
        };

        for (var attempt = 1; ; attempt++)
        {
            try
            {
                var connection = factory.CreateConnection();
                using (var channel = connection.CreateModel())
                {
                    RabbitMqTopology.Declare(channel, o);
                }

                logger.LogInformation("Connected to RabbitMQ at {Host}:{Port}", o.HostName, o.Port);
                return connection;
            }
            catch (BrokerUnreachableException ex) when (attempt < 30)
            {
                logger.LogWarning("RabbitMQ not reachable (attempt {Attempt}): {Error}", attempt, ex.Message);
                await Task.Delay(TimeSpan.FromSeconds(Math.Min(attempt * 2, 10)), ct);
            }
        }
    }

    public void Dispose()
    {
        _connection?.Dispose();
        _gate.Dispose();
    }
}

using System.Net.Sockets;
using Npgsql;
using RabbitMQ.Client.Exceptions;

namespace Crawler.Infrastructure.Messaging;

/// <summary>
/// Transient = worth retrying later (infrastructure hiccups). Everything else is a bug or bad data
/// and goes straight to the dead-letter queue instead of burning retries.
/// Note: HTTP errors while fetching a page are NOT surfaced here; the fetcher retries them itself and
/// records a failed page, so one broken link never blocks or dead-letters a job.
/// </summary>
public static class FailureClassifier
{
    public static bool IsTransient(Exception ex) => ex switch
    {
        InvalidMessageException => false,
        NpgsqlException npgsql => npgsql.IsTransient || npgsql is not PostgresException,
        TimeoutException => true,
        SocketException => true,
        IOException => true,
        HttpRequestException => true,
        BrokerUnreachableException or AlreadyClosedException or OperationInterruptedException => true,
        AggregateException agg => agg.InnerExceptions.All(IsTransient),
        _ => ex.InnerException is not null && IsTransient(ex.InnerException)
    };
}

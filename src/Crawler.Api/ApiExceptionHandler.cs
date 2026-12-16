using Crawler.Application.Jobs;
using Crawler.Infrastructure.Messaging;
using Microsoft.AspNetCore.Diagnostics;
using Npgsql;
using RabbitMQ.Client.Exceptions;

namespace Crawler.Api;

/// <summary>Maps exceptions to RFC 7807 problem responses.</summary>
public sealed class ApiExceptionHandler(IProblemDetailsService problemDetails, ILogger<ApiExceptionHandler> logger) : IExceptionHandler
{
    public async ValueTask<bool> TryHandleAsync(HttpContext context, Exception exception, CancellationToken ct)
    {
        var (status, title) = exception switch
        {
            JobValidationException => (StatusCodes.Status400BadRequest, "Invalid request"),
            BrokerUnreachableException or AlreadyClosedException or OperationInterruptedException
                => (StatusCodes.Status503ServiceUnavailable, "Message broker unavailable"),
            NpgsqlException => (StatusCodes.Status503ServiceUnavailable, "Database unavailable"),
            _ when FailureClassifier.IsTransient(exception) => (StatusCodes.Status503ServiceUnavailable, "Temporarily unavailable"),
            _ => (StatusCodes.Status500InternalServerError, "Unexpected error")
        };

        if (status >= 500)
        {
            logger.LogError(exception, "Request failed: {Title}", title);
        }

        context.Response.StatusCode = status;
        return await problemDetails.TryWriteAsync(new ProblemDetailsContext
        {
            HttpContext = context,
            Exception = exception,
            ProblemDetails =
            {
                Status = status,
                Title = title,
                Detail = status == StatusCodes.Status400BadRequest ? exception.Message : null,
                Extensions = { ["correlationId"] = CorrelationIdMiddleware.Get(context) }
            }
        });
    }
}

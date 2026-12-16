using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace Crawler.Infrastructure.Logging;

public static class LoggingSetup
{
    /// <summary>
    /// Structured JSON logs on stdout (container friendly). Scopes carry JobId / CorrelationId / MessageId
    /// so every line of one crawl can be found with a single filter. Set Logging:Format=simple for local dev.
    /// </summary>
    public static ILoggingBuilder AddCrawlerLogging(this ILoggingBuilder logging, IConfiguration configuration)
    {
        logging.ClearProviders();
        if (string.Equals(configuration["Logging:Format"], "simple", StringComparison.OrdinalIgnoreCase))
        {
            logging.AddSimpleConsole(o => { o.IncludeScopes = true; o.SingleLine = true; o.TimestampFormat = "HH:mm:ss "; });
        }
        else
        {
            logging.AddJsonConsole(o => { o.IncludeScopes = true; o.TimestampFormat = "yyyy-MM-ddTHH:mm:ss.fffZ"; o.UseUtcTimestamp = true; });
        }

        return logging;
    }
}

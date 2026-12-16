using Crawler.Application;
using Crawler.Application.Abstractions;
using Crawler.Application.Crawling;
using Crawler.Application.Jobs;
using Crawler.Infrastructure.Fetching;
using Crawler.Infrastructure.Health;
using Crawler.Infrastructure.Messaging;
using Crawler.Infrastructure.Persistence;
using Dapper;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Http.Resilience;
using Microsoft.Extensions.Options;
using Npgsql;

namespace Crawler.Infrastructure;

public static class DependencyInjection
{
    /// <summary>Shared by API and Worker: options, database, broker connection + publisher.</summary>
    public static IServiceCollection AddCrawlerCore(this IServiceCollection services, IConfiguration configuration)
    {
        DefaultTypeMap.MatchNamesWithUnderscores = true;

        services.Configure<CrawlOptions>(configuration.GetSection(CrawlOptions.SectionName));
        services.Configure<RabbitMqOptions>(configuration.GetSection(RabbitMqOptions.SectionName));
        services.AddSingleton(TimeProvider.System);

        var connectionString = configuration.GetConnectionString("Postgres")
            ?? throw new InvalidOperationException("ConnectionStrings:Postgres is not configured.");
        services.AddSingleton(_ => NpgsqlDataSource.Create(connectionString));
        services.AddSingleton<DatabaseInitializer>();

        services.AddSingleton<RabbitMqConnection>();
        services.AddSingleton<ICrawlTaskPublisher, RabbitMqTaskPublisher>();

        services.AddHealthChecks()
            .AddCheck<PostgresHealthCheck>("postgres")
            .AddCheck<RabbitMqHealthCheck>("rabbitmq");

        return services;
    }

    public static IServiceCollection AddCrawlerApi(this IServiceCollection services)
    {
        services.AddSingleton<IJobRepository, PostgresJobRepository>();
        services.AddScoped<JobService>();
        services.AddSingleton<JobOutboxPublisher>();
        services.AddHostedService(sp => sp.GetRequiredService<JobOutboxPublisher>());
        return services;
    }

    public static IServiceCollection AddCrawlerWorker(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddSingleton<ICrawlStore, PostgresCrawlStore>();
        services.AddSingleton<IHtmlLinkExtractor, AngleSharpLinkExtractor>();
        services.AddScoped<CrawlPageHandler>();
        services.AddPageFetcher(configuration);

        services.AddSingleton<ConsumerState>();
        services.AddHostedService<CrawlTaskConsumer>();
        services.AddHealthChecks().AddCheck<ConsumerHealthCheck>("consumer");
        return services;
    }

    public static IServiceCollection AddPageFetcher(this IServiceCollection services, IConfiguration configuration)
    {
        services.Configure<FetcherOptions>(configuration.GetSection(FetcherOptions.SectionName));
        var fetcher = configuration.GetSection(FetcherOptions.SectionName).Get<FetcherOptions>() ?? new FetcherOptions();

        services.AddTransient<IPageFetcher, SampleSiteFetcher>();
        services.AddHttpClient<HttpPageFetcher>(client =>
            {
                client.DefaultRequestHeaders.UserAgent.ParseAdd(fetcher.UserAgent);
                client.Timeout = Timeout.InfiniteTimeSpan; // the resilience pipeline owns timeouts
            })
            .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler
            {
                AllowAutoRedirect = true,
                MaxAutomaticRedirections = fetcher.MaxRedirects,
                AutomaticDecompression = System.Net.DecompressionMethods.All,
                PooledConnectionLifetime = TimeSpan.FromMinutes(2),
                UseCookies = false,
                UseProxy = false,
                // Runs for every connection, including each redirect hop: blocks private/internal targets (SSRF).
                ConnectCallback = (context, ct) => NetworkGuard.ConnectToPublicAddressAsync(context.DnsEndPoint, fetcher.AllowPrivateNetworks, ct)
            })
            .AddStandardResilienceHandler(o =>
            {
                o.AttemptTimeout.Timeout = TimeSpan.FromSeconds(fetcher.AttemptTimeoutSeconds);
                o.TotalRequestTimeout.Timeout = TimeSpan.FromSeconds(fetcher.TotalTimeoutSeconds);
                o.Retry.MaxRetryAttempts = fetcher.MaxRetries;
                o.Retry.Delay = TimeSpan.FromMilliseconds(500);
                o.Retry.UseJitter = true;
                o.CircuitBreaker.SamplingDuration = TimeSpan.FromSeconds(Math.Max(30, fetcher.AttemptTimeoutSeconds * 2));
            })
            // One circuit breaker per target host: a dead site must not break crawling of other sites.
            .SelectPipelineByAuthority();

        return services;
    }
}

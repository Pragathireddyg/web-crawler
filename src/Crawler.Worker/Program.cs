using Crawler.Infrastructure;
using Crawler.Infrastructure.Health;
using Crawler.Infrastructure.Logging;
using Crawler.Infrastructure.Persistence;

// The worker is a tiny web host only so it can expose /health; all real work happens in CrawlTaskConsumer.
var builder = WebApplication.CreateBuilder(args);

builder.Logging.AddCrawlerLogging(builder.Configuration);
builder.Services.AddCrawlerCore(builder.Configuration).AddCrawlerWorker(builder.Configuration);

var app = builder.Build();

await app.Services.GetRequiredService<DatabaseInitializer>().InitializeAsync(app.Lifetime.ApplicationStopping);

app.MapCrawlerHealth();
app.Run();

using System.Text.Json.Serialization;
using Crawler.Api;
using Crawler.Api.Endpoints;
using Crawler.Infrastructure;
using Crawler.Infrastructure.Health;
using Crawler.Infrastructure.Logging;
using Crawler.Infrastructure.Persistence;

var builder = WebApplication.CreateBuilder(args);

builder.Logging.AddCrawlerLogging(builder.Configuration);
builder.Services.AddCrawlerCore(builder.Configuration).AddCrawlerApi();
builder.Services.AddProblemDetails();
builder.Services.AddExceptionHandler<ApiExceptionHandler>();
builder.Services.ConfigureHttpJsonOptions(o => o.SerializerOptions.Converters.Add(new JsonStringEnumConverter()));
builder.Services.AddCors(o => o.AddDefaultPolicy(p => p
    .WithOrigins(builder.Configuration.GetSection("Cors:Origins").Get<string[]>() ?? ["http://localhost:5173"])
    .AllowAnyHeader().AllowAnyMethod().WithExposedHeaders(CorrelationIdMiddleware.HeaderName)));

var app = builder.Build();

await app.Services.GetRequiredService<DatabaseInitializer>().InitializeAsync(app.Lifetime.ApplicationStopping);

app.UseExceptionHandler();
app.UseMiddleware<CorrelationIdMiddleware>();
app.UseCors();

app.MapJobEndpoints();
app.MapCrawlerHealth();

app.Run();

public partial class Program;

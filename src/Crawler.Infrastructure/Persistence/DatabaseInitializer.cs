using System.Reflection;
using Dapper;
using Microsoft.Extensions.Logging;
using Npgsql;

namespace Crawler.Infrastructure.Persistence;

public sealed class DatabaseInitializer(NpgsqlDataSource dataSource, ILogger<DatabaseInitializer> logger)
{
    private const long AdvisoryLockKey = 4_242_001;

    /// <summary>Applies the schema, waiting for the database to come up (docker-compose start order).</summary>
    public async Task InitializeAsync(CancellationToken ct)
    {
        var schema = await ReadSchemaAsync();
        var delay = TimeSpan.FromSeconds(1);

        for (var attempt = 1; ; attempt++)
        {
            try
            {
                await using var connection = await dataSource.OpenConnectionAsync(ct);
                await using var tx = await connection.BeginTransactionAsync(ct);
                // Serialises API + Worker running the script at the same time.
                await connection.ExecuteAsync("SELECT pg_advisory_xact_lock(@key)", new { key = AdvisoryLockKey }, tx);
                await connection.ExecuteAsync(schema, transaction: tx);
                await tx.CommitAsync(ct);
                logger.LogInformation("Database schema is up to date");
                return;
            }
            catch (NpgsqlException ex) when (attempt < 30 && !ct.IsCancellationRequested)
            {
                logger.LogWarning("Database not ready (attempt {Attempt}): {Error}", attempt, ex.Message);
                await Task.Delay(delay, ct);
                delay = TimeSpan.FromSeconds(Math.Min(delay.TotalSeconds * 2, 5));
            }
        }
    }

    private static async Task<string> ReadSchemaAsync()
    {
        var assembly = Assembly.GetExecutingAssembly();
        var name = assembly.GetManifestResourceNames().Single(n => n.EndsWith("schema.sql", StringComparison.Ordinal));
        await using var stream = assembly.GetManifestResourceStream(name)!;
        using var reader = new StreamReader(stream);
        return await reader.ReadToEndAsync();
    }
}

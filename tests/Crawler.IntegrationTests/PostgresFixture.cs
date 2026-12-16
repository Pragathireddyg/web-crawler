using Crawler.Infrastructure.Persistence;
using Dapper;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;
using Testcontainers.PostgreSql;

namespace Crawler.IntegrationTests;

/// <summary>Real PostgreSQL in a throwaway container (requires Docker), with the production schema applied.</summary>
public sealed class PostgresFixture : IAsyncLifetime
{
    private readonly PostgreSqlContainer _container = new PostgreSqlBuilder().WithImage("postgres:16-alpine").Build();

    public NpgsqlDataSource DataSource { get; private set; } = null!;

    public async Task InitializeAsync()
    {
        await _container.StartAsync();
        DefaultTypeMap.MatchNamesWithUnderscores = true;
        DataSource = NpgsqlDataSource.Create(_container.GetConnectionString());
        await new DatabaseInitializer(DataSource, NullLogger<DatabaseInitializer>.Instance).InitializeAsync(CancellationToken.None);
    }

    public async Task DisposeAsync()
    {
        await DataSource.DisposeAsync();
        await _container.DisposeAsync();
    }
}

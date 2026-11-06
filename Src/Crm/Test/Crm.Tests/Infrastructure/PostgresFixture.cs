using Crm.Infrastructure.Adapters.Outbound.EntityFramework;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using Testcontainers.PostgreSql;

namespace Crm.Tests.Infrastructure;

/// <summary>
/// PostgreSQL real levantado con Testcontainers. El esquema se crea aplicando las migraciones EF de CRM,
/// de modo que los tests también validan las migraciones (incluido el OnDelete Restrict).
/// </summary>
public sealed class PostgresFixture : IAsyncLifetime
{
    private readonly PostgreSqlContainer _container = new PostgreSqlBuilder()
        .WithImage("postgres:16-alpine")
        .Build();

    private NpgsqlDataSource _dataSource = null!;

    public string ConnectionString => _container.GetConnectionString();

    public async Task InitializeAsync()
    {
        await _container.StartAsync();

        var builder = new NpgsqlDataSourceBuilder(ConnectionString);
        builder.EnableDynamicJson();
        _dataSource = builder.Build();

        await using var context = CreateContext();
        await context.Database.MigrateAsync();
    }

    public async Task DisposeAsync()
    {
        await _dataSource.DisposeAsync();
        await _container.DisposeAsync();
    }

    /// <summary>Deja vacías las tablas del RiskEngine (incluida la matriz sembrada por las migraciones).</summary>
    public async Task ResetRiskEngineAsync()
    {
        await using var context = CreateContext();
        await context.Database.ExecuteSqlRawAsync(
            "TRUNCATE risk_matrix_rules, score_card_entries, risk_evaluations, risk_matrices, risk_rules CASCADE");
    }

    public CrmDbContext CreateContext()
    {
        var options = new DbContextOptionsBuilder<CrmDbContext>()
            .UseNpgsql(_dataSource)
            .UseQueryTrackingBehavior(QueryTrackingBehavior.NoTracking)
            .Options;
        return new CrmDbContext(options);
    }
}

[CollectionDefinition(Name)]
public class PostgresCollection : ICollectionFixture<PostgresFixture>
{
    public const string Name = "postgres";
}

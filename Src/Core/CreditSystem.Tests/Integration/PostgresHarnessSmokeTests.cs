using Dapper;
using FluentAssertions;

namespace CreditSystem.Tests.Integration;

[Collection(PostgresCollection.Name)]
public class PostgresHarnessSmokeTests
{
    private readonly PostgresIntegrationFixture _db;

    public PostgresHarnessSmokeTests(PostgresIntegrationFixture db) => _db = db;

    [PostgresFact]
    public async Task ScratchDatabase_IsCreated_WithEventStoreSchema_AndSnapshotFunctionsAvailable()
    {
        await using var connection = await _db.OpenAsync();

        var tables = (await connection.QueryAsync<string>(
            "SELECT table_name FROM information_schema.tables WHERE table_schema = 'public'")).ToList();
        tables.Should().Contain(new[] { "event_streams", "stored_events", "event_outbox", "projection_checkpoints" });

        // La corrección del despachador (grupo 7) depende de pg_snapshot_xmin (PostgreSQL 13+).
        var xmin = await connection.QuerySingleAsync<long>("SELECT pg_snapshot_xmin(pg_current_snapshot())::text::bigint");
        xmin.Should().BeGreaterThan(0);
    }
}

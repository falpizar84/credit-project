using Dapper;
using Npgsql;

namespace CreditSystem.Tests.Integration;

/// <summary>
/// Base de datos desechable para pruebas de integración. Crea una base nueva (credit_it_*) en el
/// servidor indicado por CREDIT_TEST_PG_ADMIN, aplica el DDL mínimo del event store y la elimina al terminar.
/// Nunca toca bases existentes. Si la variable no está definida, las pruebas se omiten.
/// </summary>
public sealed class PostgresIntegrationFixture : IAsyncLifetime
{
    public const string AdminEnvVar = "CREDIT_TEST_PG_ADMIN";

    private string? _adminConnectionString;
    private string? _databaseName;

    public static bool IsConfigured => !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(AdminEnvVar));

    public string ConnectionString { get; private set; } = string.Empty;

    public async Task InitializeAsync()
    {
        if (!IsConfigured) return;

        _adminConnectionString = Environment.GetEnvironmentVariable(AdminEnvVar)!;
        _databaseName = $"credit_it_{Guid.NewGuid():N}";

        await using (var admin = new NpgsqlConnection(_adminConnectionString))
        {
            await admin.ExecuteAsync($"CREATE DATABASE \"{_databaseName}\"");
        }

        var builder = new NpgsqlConnectionStringBuilder(_adminConnectionString) { Database = _databaseName };
        ConnectionString = builder.ConnectionString;

        await using var connection = new NpgsqlConnection(ConnectionString);
        await connection.ExecuteAsync(EventStoreSchema);
    }

    public async Task DisposeAsync()
    {
        if (_databaseName is null || _adminConnectionString is null) return;

        NpgsqlConnection.ClearAllPools();
        await using var admin = new NpgsqlConnection(_adminConnectionString);
        await admin.ExecuteAsync($"DROP DATABASE IF EXISTS \"{_databaseName}\" WITH (FORCE)");
    }

    public async Task<NpgsqlConnection> OpenAsync()
    {
        var connection = new NpgsqlConnection(ConnectionString);
        await connection.OpenAsync();
        return connection;
    }

    /// <summary>
    /// DDL mínimo reconstruido a partir del SQL que ejecuta el código (no hay migración base en el repo;
    /// ver el cambio pendiente baseline-schema-migration). Cubre solo lo que usan estas pruebas.
    /// </summary>
    private const string EventStoreSchema = @"
        CREATE TABLE event_streams (
            stream_id   UUID PRIMARY KEY,
            stream_type VARCHAR(100) NOT NULL,
            version     INT NOT NULL,
            created_at  TIMESTAMPTZ NOT NULL,
            updated_at  TIMESTAMPTZ NOT NULL
        );

        CREATE TABLE stored_events (
            id            UUID PRIMARY KEY,
            stream_id     UUID NOT NULL REFERENCES event_streams(stream_id),
            event_type    VARCHAR(200) NOT NULL,
            event_data    JSONB NOT NULL,
            metadata      JSONB,
            version       INT NOT NULL,
            hash          VARCHAR(128) NOT NULL,
            previous_hash VARCHAR(128),
            occurred_at   TIMESTAMPTZ NOT NULL,
            stored_at     TIMESTAMPTZ NOT NULL,
            sequence      BIGSERIAL,
            UNIQUE (stream_id, version)
        );
        CREATE INDEX idx_stored_events_sequence ON stored_events(sequence ASC);

        CREATE TABLE event_snapshots (
            id         UUID PRIMARY KEY DEFAULT gen_random_uuid(),
            stream_id  UUID NOT NULL REFERENCES event_streams(stream_id),
            state_data JSONB NOT NULL,
            version    INT NOT NULL,
            created_at TIMESTAMPTZ DEFAULT NOW(),
            CONSTRAINT unique_snapshot_version UNIQUE (stream_id, version)
        );

        CREATE TABLE event_outbox (
            id         UUID PRIMARY KEY,
            event_id   UUID NOT NULL REFERENCES stored_events(id),
            destination VARCHAR(100) NOT NULL,
            status     VARCHAR(20) NOT NULL,
            created_at TIMESTAMPTZ NOT NULL
        );

        CREATE TABLE projection_checkpoints (
            projector_name VARCHAR(100) PRIMARY KEY,
            last_sequence  BIGINT NOT NULL DEFAULT 0,
            updated_at     TIMESTAMPTZ NOT NULL DEFAULT NOW()
        );

        CREATE TABLE projection_failures (
            id             UUID PRIMARY KEY DEFAULT gen_random_uuid(),
            event_id       UUID NOT NULL REFERENCES stored_events(id),
            stream_id      UUID NOT NULL,
            event_type     VARCHAR(100) NOT NULL,
            projector_name VARCHAR(100) NOT NULL,
            error_message  TEXT NOT NULL,
            occurred_at    TIMESTAMPTZ NOT NULL DEFAULT NOW(),
            attempts       INT NOT NULL DEFAULT 1,
            resolved       BOOLEAN NOT NULL DEFAULT false,
            resolved_at    TIMESTAMPTZ
        );";
}

/// <summary>Omite la prueba cuando no hay servidor Postgres de pruebas configurado.</summary>
public sealed class PostgresFactAttribute : FactAttribute
{
    public PostgresFactAttribute()
    {
        if (!PostgresIntegrationFixture.IsConfigured)
            Skip = $"Define {PostgresIntegrationFixture.AdminEnvVar} para ejecutar pruebas de integración con Postgres.";
    }
}

[CollectionDefinition(Name)]
public sealed class PostgresCollection : ICollectionFixture<PostgresIntegrationFixture>
{
    public const string Name = "postgres-integration";
}

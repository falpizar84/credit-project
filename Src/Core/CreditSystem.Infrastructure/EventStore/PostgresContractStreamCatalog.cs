using CreditSystem.Domain.Abstractions.EventStore;
using Dapper;
using Npgsql;

namespace CreditSystem.Infrastructure.EventStore;

/// <summary>
/// Enumera contratos desde <c>event_streams</c> (parte del event store, no una proyección).
/// </summary>
public class PostgresContractStreamCatalog : IContractStreamCatalog
{
    private readonly string _connectionString;

    public PostgresContractStreamCatalog(string connectionString)
    {
        _connectionString = connectionString;
    }

    public async Task<IReadOnlyList<Guid>> GetStreamIdsAsync(
        string streamType,
        Guid? afterStreamId,
        int pageSize,
        CancellationToken ct = default)
    {
        if (pageSize <= 0)
            throw new ArgumentOutOfRangeException(nameof(pageSize), "Page size must be positive");

        const string sql = @"
            SELECT stream_id
            FROM event_streams
            WHERE stream_type = @StreamType
              AND (@After::uuid IS NULL OR stream_id > @After::uuid)
            ORDER BY stream_id
            LIMIT @PageSize";

        await using var connection = new NpgsqlConnection(_connectionString);
        var ids = await connection.QueryAsync<Guid>(new CommandDefinition(
            sql,
            new { StreamType = streamType, After = afterStreamId, PageSize = pageSize },
            cancellationToken: ct));

        return ids.ToList().AsReadOnly();
    }

    public async Task<IReadOnlyList<Guid>> GetLoanStreamIdsByCustomerAsync(Guid customerId, CancellationToken ct = default)
    {
        // Usa idx_stored_events_contract_created_customer (migración 20260815).
        const string sql = @"
            SELECT stream_id
            FROM stored_events
            WHERE event_type = 'ContractCreated'
              AND (event_data->>'customerId') = @CustomerId";

        await using var connection = new NpgsqlConnection(_connectionString);
        var ids = await connection.QueryAsync<Guid>(new CommandDefinition(
            sql, new { CustomerId = customerId.ToString() }, cancellationToken: ct));

        return ids.ToList().AsReadOnly();
    }
}

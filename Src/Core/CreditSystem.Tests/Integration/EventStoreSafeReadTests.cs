using CreditSystem.Infrastructure.EventStore;
using Dapper;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;

namespace CreditSystem.Tests.Integration;

/// <summary>
/// Dos transacciones concurrentes sobre stored_events: la de sequence menor confirma después.
/// El dispatcher no debe avanzar el checkpoint sobre ese hueco (se perdería el evento).
/// </summary>
[Collection(PostgresCollection.Name)]
public class EventStoreSafeReadTests
{
    private readonly PostgresIntegrationFixture _db;

    public EventStoreSafeReadTests(PostgresIntegrationFixture db) => _db = db;

    private PostgresEventStore Store() =>
        new(_db.ConnectionString, new JsonEventSerializer(), new Sha256HashGenerator(),
            NullLogger<PostgresEventStore>.Instance);

    private static async Task<Guid> InsertEventAsync(NpgsqlConnection c, NpgsqlTransaction tx, string type)
    {
        var streamId = Guid.NewGuid();
        var eventId = Guid.NewGuid();
        await c.ExecuteAsync(
            "INSERT INTO event_streams(stream_id, stream_type, version, created_at, updated_at) VALUES (@s,'T',1,now(),now())",
            new { s = streamId }, tx);
        await c.ExecuteAsync(
            @"INSERT INTO stored_events(id, stream_id, event_type, event_data, version, hash, occurred_at, stored_at)
              VALUES (@e,@s,@t,'{}'::jsonb,1,'h',now(),now())",
            new { e = eventId, s = streamId, t = type }, tx);
        return eventId;
    }

    private async Task<long> MaxSequenceAsync()
    {
        await using var c = await _db.OpenAsync();
        return await c.ExecuteScalarAsync<long>("SELECT COALESCE(MAX(sequence),0) FROM stored_events");
    }

    [PostgresFact]
    public async Task LowerSequenceCommittingLater_IsNotSkipped_AndOrderIsPreserved()
    {
        var from = await MaxSequenceAsync();

        await using var slow = await _db.OpenAsync();
        await using var slowTx = await slow.BeginTransactionAsync();
        var slowEvent = await InsertEventAsync(slow, slowTx, "Slow");      // sequence menor, sin confirmar

        await using var fast = await _db.OpenAsync();
        await using var fastTx = await fast.BeginTransactionAsync();
        var fastEvent = await InsertEventAsync(fast, fastTx, "Fast");      // sequence mayor
        await fastTx.CommitAsync();                                        // confirma primero

        var store = Store();

        // Mientras la lenta siga abierta, el lote se corta antes del hueco: no se entrega "Fast".
        var during = (await store.GetEventsSinceSequenceAsync(from, 100)).ToList();
        during.Should().BeEmpty();

        await slowTx.CommitAsync();

        var after = (await store.GetEventsSinceSequenceAsync(from, 100)).ToList();
        after.Select(e => e.Id).Should().Equal(slowEvent, fastEvent);
        after.Select(e => e.Sequence).Should().BeInAscendingOrder();
    }

    [PostgresFact]
    public async Task RolledBackTransaction_LeavesGap_WithoutBlockingLaterEvents()
    {
        var from = await MaxSequenceAsync();

        await using var doomed = await _db.OpenAsync();
        await using var doomedTx = await doomed.BeginTransactionAsync();
        await InsertEventAsync(doomed, doomedTx, "Doomed");
        await doomedTx.RollbackAsync();                                    // consume una sequence y deja hueco

        await using var ok = await _db.OpenAsync();
        await using var okTx = await ok.BeginTransactionAsync();
        var okEvent = await InsertEventAsync(ok, okTx, "Ok");
        await okTx.CommitAsync();

        var batch = (await Store().GetEventsSinceSequenceAsync(from, 100)).ToList();

        batch.Select(e => e.Id).Should().Equal(okEvent);
        batch[0].Sequence.Should().BeGreaterThan(from + 1, "la sequence revertida queda como hueco");
    }

    [PostgresFact]
    public async Task CommittedEvents_AreAllReturned_WhenNoOpenTransaction()
    {
        var from = await MaxSequenceAsync();
        await using var c = await _db.OpenAsync();
        await using var tx = await c.BeginTransactionAsync();
        var a = await InsertEventAsync(c, tx, "A");
        var b = await InsertEventAsync(c, tx, "B");
        await tx.CommitAsync();

        var batch = (await Store().GetEventsSinceSequenceAsync(from, 100)).ToList();
        batch.Select(e => e.Id).Should().Equal(a, b);
    }

    [PostgresFact]
    public async Task AppendAsync_AssignsXid_BeforeReservingSequence_AndEventsAreReadable()
    {
        var from = await MaxSequenceAsync();
        var streamId = Guid.NewGuid();
        var evt = new CreditSystem.Domain.Aggregates.RevolvingCredit.Events.RevolvingStatementSettled
        {
            EventId = Guid.NewGuid(), AggregateId = streamId, OccurredAt = DateTime.UtcNow, Version = 1,
            StatementId = Guid.NewGuid(), SettledAt = DateTime.UtcNow
        };

        await Store().AppendAsync(streamId, "RevolvingCredit", new[] { evt }, 0);

        var batch = (await Store().GetEventsSinceSequenceAsync(from, 100)).ToList();
        batch.Should().ContainSingle(e => e.StreamId == streamId);
    }
}

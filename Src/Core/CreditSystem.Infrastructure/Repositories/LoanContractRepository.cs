using CreditSystem.Domain.Abstractions;
using CreditSystem.Domain.Abstractions.EventStore;
using CreditSystem.Domain.Abstractions.Services;
using CreditSystem.Domain.Aggregates.LoanContract;
using CreditSystem.Domain.Abstractions.Events;
using CreditSystem.Infrastructure.EventStore;
using Microsoft.Extensions.Logging;

namespace CreditSystem.Infrastructure.Repositories;

// Infrastructure/Repositories/LoanContractRepository.cs
public class LoanContractRepository : ILoanContractRepository
{
    private readonly IEventStore _eventStore;
    private readonly ILogger<LoanContractRepository> _logger;
    private readonly IBusinessDateProvider? _businessDate;
    private const int SnapshotInterval = 50; // Snapshot cada 50 eventos

    public LoanContractRepository(
        IEventStore eventStore,
        ILogger<LoanContractRepository> logger,
        IBusinessDateProvider? businessDate = null)
    {
        _eventStore = eventStore;
        _logger = logger;
        _businessDate = businessDate;
    }

    public async Task<LoanContractAggregate?> GetByIdAsync(Guid id, CancellationToken ct = default)
    {
        // Intentar cargar desde snapshot
        var (snapshot, snapshotVersion) = await _eventStore
            .GetLatestSnapshotAsync<LoanContractState>(id, ct);

        IReadOnlyList<IDomainEvent> events;

        if (snapshot != null)
        {
            // Cargar solo eventos después del snapshot
            events = await _eventStore.GetEventsAsync(id, snapshotVersion + 1, ct);
            _logger.LogDebug(
                "Loaded aggregate {Id} from snapshot v{Version} + {EventCount} events",
                id, snapshotVersion, events.Count);
        }
        else
        {
            // Cargar todos los eventos
            events = await _eventStore.GetEventsAsync(id, 0, ct);
            
            if (!events.Any())
                return null;
        }

        var aggregate = new LoanContractAggregate(snapshot, events);

        // D-08: todo aggregate cargado opera con la fecha contable vigente, no con el reloj del sistema.
        if (_businessDate is not null)
            aggregate.WithBusinessDate((await _businessDate.GetAsync(ct)).ToDateTime(TimeOnly.MinValue));

        return aggregate;
    }

    public async Task SaveAsync(LoanContractAggregate aggregate, CancellationToken ct = default)
    {
        var uncommitted = aggregate.UncommittedEvents;

        if (!uncommitted.Any())
            return;

        await _eventStore.AppendAsync(
            aggregate.Id,
            ContractStreamTypes.LoanContract,
            uncommitted,
            aggregate.State.Version - uncommitted.Count,
            ct);

        // Guardar snapshot si es necesario
        if (aggregate.State.Version % SnapshotInterval == 0)
        {
            await _eventStore.SaveSnapshotAsync(
                aggregate.Id,
                aggregate.State,
                aggregate.State.Version,
                ct);
        }

        aggregate.ClearUncommittedEvents();
    }
}
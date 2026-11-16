using CreditSystem.Domain.Abstractions.Services;
using CreditSystem.Domain.Abstractions.EventStore;
using CreditSystem.Domain.Abstractions.Repositories;
using CreditSystem.Domain.Aggregates.RevolvingCredit;

namespace CreditSystem.Infrastructure.Repositories;

// Infrastructure/Repositories/RevolvingCreditRepository.cs

public class RevolvingCreditRepository : IRevolvingCreditRepository
{
    private readonly IEventStore _eventStore;
    private const string StreamType = ContractStreamTypes.RevolvingCredit;

    private readonly IBusinessDateProvider? _businessDate;

    public RevolvingCreditRepository(IEventStore eventStore, IBusinessDateProvider? businessDate = null)
    {
        _eventStore = eventStore;
        _businessDate = businessDate;
    }

    public async Task<RevolvingCreditAggregate?> GetByIdAsync(Guid id, CancellationToken ct = default)
    {
        var events = await _eventStore.GetEventsAsync(id, 0, ct);

        if (!events.Any())
            return null;

        var aggregate = new RevolvingCreditAggregate(null, events);

        // D-08: todo aggregate cargado opera con la fecha contable vigente, no con el reloj del sistema.
        if (_businessDate is not null)
            aggregate.WithBusinessDate((await _businessDate.GetAsync(ct)).ToDateTime(TimeOnly.MinValue));

        return aggregate;
    }

    public async Task SaveAsync(RevolvingCreditAggregate aggregate, CancellationToken ct = default)
    {
        var uncommitted = aggregate.UncommittedEvents.ToList();

        if (!uncommitted.Any())
            return;

        var expectedVersion = aggregate.State.Version - uncommitted.Count;

        await _eventStore.AppendAsync(
            aggregate.Id,
            StreamType,
            uncommitted,
            expectedVersion,
            ct);

        aggregate.ClearUncommittedEvents();
    }
}
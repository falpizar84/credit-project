using CreditSystem.Domain.Abstractions.EventStore;
using CreditSystem.Domain.Abstractions.Repositories;
using CreditSystem.Domain.Aggregates.BusinessDay;

namespace CreditSystem.Infrastructure.BusinessDate;

public class BusinessDayRepository : IBusinessDayRepository
{
    private readonly IEventStore _eventStore;
    private readonly BusinessDateCache _cache;

    public BusinessDayRepository(IEventStore eventStore, BusinessDateCache cache)
    {
        _eventStore = eventStore;
        _cache = cache;
    }

    public async Task<BusinessDayAggregate?> GetAsync(string scope, CancellationToken ct = default)
    {
        var events = await _eventStore.GetEventsAsync(BusinessDayAggregate.StreamIdFor(scope), 0, ct);
        return events.Count == 0 ? null : new BusinessDayAggregate(events);
    }

    public async Task SaveAsync(BusinessDayAggregate aggregate, CancellationToken ct = default)
    {
        var uncommitted = aggregate.UncommittedEvents.ToList();
        if (uncommitted.Count == 0)
            return;

        await _eventStore.AppendAsync(
            aggregate.Id,
            BusinessDayAggregate.StreamType,
            uncommitted,
            aggregate.State.Version - uncommitted.Count,
            ct);

        aggregate.ClearUncommittedEvents();
        _cache.Invalidate();
    }
}

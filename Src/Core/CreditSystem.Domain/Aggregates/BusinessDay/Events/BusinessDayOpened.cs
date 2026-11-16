using CreditSystem.Domain.Abstractions.Events;

namespace CreditSystem.Domain.Aggregates.BusinessDay.Events;

/// <summary>Primer evento de un ámbito: fija la fecha contable inicial.</summary>
public record BusinessDayOpened : DomainEvent
{
    public string Scope { get; init; } = BusinessDayAggregate.DefaultScope;
    public DateOnly Date { get; init; }
    public string OpenedBy { get; init; } = "system";
}

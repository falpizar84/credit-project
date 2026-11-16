using CreditSystem.Domain.Abstractions.Events;

namespace CreditSystem.Domain.Aggregates.BusinessDay.Events;

/// <summary>La fecha contable avanzó. El instante real queda en <see cref="DomainEvent.OccurredAt"/>.</summary>
public record BusinessDateAdvanced : DomainEvent
{
    public string Scope { get; init; } = BusinessDayAggregate.DefaultScope;
    public DateOnly PreviousDate { get; init; }
    public DateOnly NewDate { get; init; }
    public string AdvancedBy { get; init; } = "system";
    public string Reason { get; init; } = string.Empty;
}

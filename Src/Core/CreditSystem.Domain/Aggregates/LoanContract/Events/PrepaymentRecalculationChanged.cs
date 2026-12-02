using CreditSystem.Domain.Abstractions.Events;
using CreditSystem.Domain.Enums;

namespace CreditSystem.Domain.Aggregates.LoanContract.Events;

/// <summary>El cliente cambió cómo se recalcula el plan cuando abona a capital.</summary>
public record PrepaymentRecalculationChanged : DomainEvent
{
    public PrepaymentRecalculation Previous { get; init; }
    public PrepaymentRecalculation New { get; init; }
}

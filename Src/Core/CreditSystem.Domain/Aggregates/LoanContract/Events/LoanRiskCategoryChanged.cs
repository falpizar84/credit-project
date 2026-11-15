using CreditSystem.Domain.Abstractions.Events;
using CreditSystem.Domain.Enums;

namespace CreditSystem.Domain.Aggregates.LoanContract.Events;

/// <summary>
/// La categoría de riesgo del préstamo cambió (clasificación automática o reclasificación manual).
/// Es un evento del stream del préstamo: la categoría y la provisión vigentes viven en el aggregate.
/// </summary>
public record LoanRiskCategoryChanged : DomainEvent
{
    public LoanRiskCategory? PreviousCategory { get; init; }
    public LoanRiskCategory NewCategory { get; init; }
    public int DaysOverdue { get; init; }
    public decimal EstimatedProvision { get; init; }
    public bool IsManual { get; init; }
    public DateTime ClassifiedAt { get; init; }
}

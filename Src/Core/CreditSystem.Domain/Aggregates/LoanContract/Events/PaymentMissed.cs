using CreditSystem.Domain.Abstractions.Events;
using CreditSystem.Domain.ValueObjects;

namespace CreditSystem.Domain.Aggregates.LoanContract.Events;

public record PaymentMissed : DomainEvent
{
    public int PaymentNumber { get; init; }
    public DateTime DueDate { get; init; }
    public Money AmountDue { get; init; }
    public int DaysOverdue { get; init; }
    public Money LateFeeApplied { get; init; }
    public Money PenaltyInterestAccrued { get; init; }

    /// <summary>Interés y capital de la cuota fijados al vencer. Nulos en eventos históricos (se toman del plan).</summary>
    public decimal? InterestDue { get; init; }
    public decimal? PrincipalDue { get; init; }

    /// <summary>Monto vencido total (cuotas vencidas más sus cargos) tras este evento. Nulo en eventos históricos.</summary>
    public decimal? OverdueAmountAfter { get; init; }

    /// <summary>Vencimiento de la cuota vencida más antigua tras este evento (nulo sin mora).</summary>
    public DateTime? PastDueSinceAfter { get; init; }
}
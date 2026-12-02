using CreditSystem.Domain.Abstractions.Events;
using CreditSystem.Domain.ValueObjects;

namespace CreditSystem.Domain.Aggregates.LoanContract.Events;

/// <summary>Interés moratorio devengado sobre el capital vencido de una cuota, por los días del periodo (posterior a la gracia).</summary>
public record PenaltyInterestAccrued : DomainEvent
{
    public int PaymentNumber { get; init; }
    public Money Amount { get; init; } = Money.Zero();
    public Money PrincipalBase { get; init; } = Money.Zero();
    public DateTime PeriodStart { get; init; }
    public DateTime PeriodEnd { get; init; }
    public decimal RatePercent { get; init; }

    /// <summary>Monto vencido total (cuotas vencidas más sus cargos) tras este evento. Nulo en eventos históricos.</summary>
    public decimal? OverdueAmountAfter { get; init; }

    /// <summary>Vencimiento de la cuota vencida más antigua tras este evento (nulo sin mora).</summary>
    public DateTime? PastDueSinceAfter { get; init; }
}

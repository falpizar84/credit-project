using CreditSystem.Domain.Abstractions.Events;
using CreditSystem.Domain.ValueObjects;

namespace CreditSystem.Domain.Aggregates.LoanContract.Events;

/// <summary>Cargo fijo por mora de una cuota vencida; uno por cuota, al terminar la gracia.</summary>
public record LateFeeCharged : DomainEvent
{
    public int PaymentNumber { get; init; }
    public Money Amount { get; init; } = Money.Zero();
    public int DaysPastDue { get; init; }

    /// <summary>Monto vencido total (cuotas vencidas más sus cargos) tras este evento. Nulo en eventos históricos.</summary>
    public decimal? OverdueAmountAfter { get; init; }

    /// <summary>Vencimiento de la cuota vencida más antigua tras este evento (nulo sin mora).</summary>
    public DateTime? PastDueSinceAfter { get; init; }
}

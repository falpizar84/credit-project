using CreditSystem.Domain.Abstractions.Events;
using CreditSystem.Domain.ValueObjects;

namespace CreditSystem.Domain.Aggregates.RevolvingCredit.Events;

/// <summary>
/// Hecho histórico: el estado de cuenta venció sin cumplirse. Se emite una sola vez por estado de cuenta;
/// un pago posterior no lo borra.
/// </summary>
public record RevolvingPaymentMissed : DomainEvent
{
    public Guid StatementId { get; init; }
    public DateTime DueDate { get; init; }
    public Money MinimumPayment { get; init; } = null!;
    public DateTime DetectedAt { get; init; }
    public int ConsecutiveMissedPayments { get; init; }
}

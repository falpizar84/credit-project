using CreditSystem.Domain.Abstractions.Events;
using CreditSystem.Domain.Enums;
using CreditSystem.Domain.ValueObjects;

namespace CreditSystem.Domain.Aggregates.RevolvingCredit.Events;

public record RevolvingPaymentApplied : DomainEvent
{
    public Guid PaymentId { get; init; }
    public Money TotalAmount { get; init; } = null!;
    public Money InterestPaid { get; init; } = null!;
    public Money FeesPaid { get; init; } = null!;
    public Money PrincipalPaid { get; init; } = null!;
    public Money NewBalance { get; init; } = null!;
    public Money AvailableCredit { get; init; } = null!;
    public PaymentMethod Method { get; init; }

    /// <summary>Fecha de negocio del pago. Nula en eventos anteriores a este campo; entonces rige <c>OccurredAt</c>.</summary>
    public DateTime? PaidAt { get; init; }
}
using CreditSystem.Domain.ValueObjects;

namespace CreditSystem.Domain.Aggregates.RevolvingCredit;

/// <summary>Obligación de pago mínimo de un estado de cuenta, derivada solo de eventos.</summary>
public record StatementObligation
{
    public Guid StatementId { get; init; }
    public DateTime DueDate { get; init; }
    public Money MinimumPayment { get; init; } = null!;
    public bool MissedRecorded { get; init; }
}

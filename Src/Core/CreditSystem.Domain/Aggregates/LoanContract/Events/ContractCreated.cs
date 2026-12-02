using CreditSystem.Domain.Abstractions.Events;
using CreditSystem.Domain.Enums;
using CreditSystem.Domain.ValueObjects;

namespace CreditSystem.Domain.Aggregates.LoanContract.Events;

public record ContractCreated : DomainEvent
{
    public Guid CustomerId { get; init; }
    public Guid? ProductId { get; init; }
    public Money Principal { get; init; }
    public InterestRate InterestRate { get; init; }
    public int TermMonths { get; init; }
    public AmortizationMethod AmortizationMethod { get; init; }
    public PaymentSchedule Schedule { get; init; }
    public Money OriginationFee { get; init; }
    public Dictionary<string, object> EvaluationMetadata { get; init; }
    public RateType RateType { get; init; } = RateType.Fixed;
    public decimal Spread { get; init; } = 0;
    public string? ReferenceRateId { get; init; }

    /// <summary>Cómo se recalcula el plan al abonar a capital. Nulo en eventos históricos (equivale a ReduceTerm).</summary>
    public PrepaymentRecalculation? PrepaymentRecalculation { get; init; }
}
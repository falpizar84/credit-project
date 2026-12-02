using CreditSystem.Domain.Abstractions.Events;
using CreditSystem.Domain.Enums;
using CreditSystem.Domain.ValueObjects;

namespace CreditSystem.Domain.Aggregates.LoanContract.Events;

public record PaymentApplied : DomainEvent
{
    public Guid PaymentId { get; init; }
    public Money TotalAmount { get; init; }
    public Money PrincipalPaid { get; init; }
    public Money InterestPaid { get; init; }
    public Money PenaltyInterestPaid { get; init; }
    public Money FeePaid { get; init; }
    public Money NewBalance { get; init; }
    public int PaymentNumber { get; init; }
    public PaymentMethod Method { get; init; }
    public Money SocialCapitalContributed { get; init; }

    /// <summary>Próxima cuota tras este pago (nulo si no quedan). Eventos históricos no lo traen.</summary>
    public DateTime? NextPaymentDueDate { get; init; }
    public decimal? NextPaymentAmount { get; init; }

    /// <summary>Reparto por cuota (cuota más antigua vencida primero). Nulo en eventos anteriores a installment-level-delinquency.</summary>
    public IReadOnlyList<InstallmentAllocation>? Allocations { get; init; }

    /// <summary>Parte del pago que, cubiertas las cuotas, redujo el capital directamente.</summary>
    public decimal? ExcessToPrincipal { get; init; }

    /// <summary>Días de atraso de la cuota vencida más antigua al momento del pago (0 sin mora).</summary>
    public int? DaysPastDue { get; init; }

    /// <summary>Monto vencido total (cuotas vencidas más sus cargos) tras este evento. Nulo en eventos históricos.</summary>
    public decimal? OverdueAmountAfter { get; init; }

    /// <summary>Vencimiento de la cuota vencida más antigua tras este evento (nulo sin mora).</summary>
    public DateTime? PastDueSinceAfter { get; init; }

    /// <summary>Estado del préstamo y cuotas pagadas tras este pago (para proyecciones). Nulos en eventos históricos.</summary>
    public CreditSystem.Domain.Enums.ContractStatus? StatusAfter { get; init; }
    public int? PaymentsMadeAfter { get; init; }

    /// <summary>
    /// Cuotas futuras recalculadas cuando el pago abonó a capital más allá de lo exigible (según la modalidad del
    /// préstamo). Reemplazan a las cuotas pendientes desde la primera de la lista; las pendientes que no figuren se eliminan.
    /// </summary>
    public IReadOnlyList<CreditSystem.Domain.ValueObjects.AmortizationEntry>? RecalculatedEntries { get; init; }
    public int? TermMonthsAfter { get; init; }
}
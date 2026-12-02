using System.Text.Json.Serialization;
using CreditSystem.Domain.Enums;

namespace CreditSystem.Domain.Aggregates.LoanContract;

/// <summary>
/// Estado de una cuota del plan (installment-level-delinquency). Los importes están en la moneda del contrato.
/// Se deriva solo de los eventos del préstamo (D-00).
/// </summary>
public record InstallmentState
{
    public int Number { get; init; }
    public DateTime DueDate { get; init; }

    /// <summary>Cuota fija del plan (interés + capital).</summary>
    public decimal Scheduled { get; init; }

    /// <summary>Interés y capital de la cuota según el plan (respaldo para eventos históricos de mora).</summary>
    public decimal PlanInterest { get; init; }
    public decimal PlanPrincipal { get; init; }
    public InstallmentStatus Status { get; init; }

    public decimal InterestPaid { get; init; }
    public decimal PrincipalPaid { get; init; }

    /// <summary>Interés y capital de la cuota fijados al vencer sin cubrirse; cero mientras no está vencida.</summary>
    public decimal InterestDue { get; init; }
    public decimal PrincipalDue { get; init; }

    public decimal LateFeePending { get; init; }
    public decimal PenaltyInterestPending { get; init; }
    public bool LateFeeCharged { get; init; }
    public DateTime? PenaltyAccruedThrough { get; init; }

    [JsonIgnore] public bool IsPastDue => Status == InstallmentStatus.PastDue;
    [JsonIgnore] public bool IsPaid => Status == InstallmentStatus.Paid;

    /// <summary>Interés + capital exigibles de la cuota: los fijados al vencer, o la cuota fija si aún no vence.</summary>
    [JsonIgnore] public decimal RegularDue => IsPastDue ? InterestDue + PrincipalDue : Scheduled;
    [JsonIgnore] public decimal RegularPending => Math.Max(0m, RegularDue - InterestPaid - PrincipalPaid);
    [JsonIgnore] public decimal InterestPending => IsPastDue ? Math.Max(0m, InterestDue - InterestPaid) : 0m;
    [JsonIgnore] public decimal PrincipalPending => IsPastDue ? Math.Max(0m, PrincipalDue - PrincipalPaid) : 0m;
    [JsonIgnore] public decimal ChargesPending => LateFeePending + PenaltyInterestPending;

    /// <summary>Lo que falta para dar la cuota por pagada, cargos incluidos.</summary>
    [JsonIgnore] public decimal TotalPending => RegularPending + ChargesPending;
}

/// <summary>Cómo un pago se repartió en una cuota. Viaja en <c>PaymentApplied</c>.</summary>
public sealed record InstallmentAllocation(
    int Number,
    decimal LateFee,
    decimal PenaltyInterest,
    decimal Interest,
    decimal Principal);

using CreditSystem.Domain.Enums;
using CreditSystem.Domain.ValueObjects;

namespace CreditSystem.Domain.Aggregates.LoanContract;

public record LoanContractState
{
    public Guid Id { get; init; }
    public Guid CustomerId { get; init; }
    public Guid? ProductId { get; init; }
    public ContractStatus Status { get; init; }
    public Money Principal { get; init; }
    public Money CurrentBalance { get; init; }
    public Money AccruedInterest { get; init; }
    public Money AccruedPenaltyInterest { get; init; }
    public Money TotalFees { get; init; }
    public Money OriginationFee { get; init; }
    public InterestRate InterestRate { get; init; }
    public RateType RateType { get; init; } = RateType.Fixed;
    public decimal Spread { get; init; } = 0;
    public string? ReferenceRateId { get; init; }
    public int TermMonths { get; init; }
    public PaymentSchedule Schedule { get; init; }
    public int PaymentsMade { get; init; }
    /// <summary>Historial: total de cuotas que han vencido sin cubrirse. No decide el estado operativo.</summary>
    public int PaymentsMissed { get; init; }

    /// <summary>Estado de cada cuota del plan. Vacío solo en snapshots anteriores; el aggregate lo reconstruye del plan.</summary>
    public IReadOnlyList<InstallmentState> Installments { get; init; } = Array.Empty<InstallmentState>();

    /// <summary>Historial de atrasos: máximo de días de atraso, último atraso y última salida de mora (fechas contables).</summary>
    public int MaxDaysPastDue { get; init; }
    public DateTime? LastPastDueAt { get; init; }
    public DateTime? LastCuredAt { get; init; }
    public DateTime? LastPaymentDate { get; init; }
    public DateTime? NextPaymentDue { get; init; }
    public DateTime? DisbursedAt { get; init; }
    public DateTime? DefaultedAt { get; init; }
    public DateTime? PaidOffAt { get; init; }
    public Money TotalSocialCapitalContributed { get; init; }
    public int Version { get; init; }
    public DateTime? LastInterestAccrualDate { get; init; }
    public AmortizationMethod AmortizationMethod { get; init; }

    /// <summary>Cómo se recalcula el plan al abonar a capital (por defecto: reducir plazo).</summary>
    public PrepaymentRecalculation PrepaymentRecalculation { get; init; } = PrepaymentRecalculation.ReduceTerm;

    // Nulos en snapshots anteriores a la clasificación de riesgo como evento; los eventos posteriores los completan.
    public LoanRiskCategory? RiskCategory { get; init; }
    public decimal? EstimatedProvision { get; init; }

    public Money TotalOwed => CurrentBalance + AccruedInterest + AccruedPenaltyInterest + TotalFees;
    public bool IsPastDue => Status == ContractStatus.PastDue;
    public bool IsActive => Status == ContractStatus.Active;

    /// <summary>El préstamo cuenta contra la regla de préstamos activos del cliente (vigente o en mora).</summary>
    public bool CountsAsActiveLoan => Status is ContractStatus.Active or ContractStatus.PastDue;

    public static LoanContractState Initial => new()
    {
        Status = ContractStatus.Draft,
        CurrentBalance = Money.Zero(),
        AccruedInterest = Money.Zero(),
        AccruedPenaltyInterest = Money.Zero(),
        TotalFees = Money.Zero(),
        OriginationFee = Money.Zero(),
        TotalSocialCapitalContributed = Money.Zero(),
        PaymentsMade = 0,
        PaymentsMissed = 0,
        Version = 0
    };
}
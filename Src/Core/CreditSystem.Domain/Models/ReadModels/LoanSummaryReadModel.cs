using System.Text.Json.Serialization;

namespace CreditSystem.Domain.Models.ReadModels;

public class LoanSummaryReadModel
{
    public Guid LoanId { get; set; }
    public Guid CustomerId { get; set; }
    public string? CustomerName { get; set; }
    public decimal Principal { get; set; }
    public decimal CurrentBalance { get; set; }
    public decimal AccruedInterest { get; set; }
    public decimal TotalFees { get; set; }
    public decimal OriginationFee { get; set; }
    public decimal AccruedPenaltyInterest { get; set; }
    public decimal InterestRate { get; set; }
    public int TermMonths { get; set; }
    public string Status { get; set; } = null!;
    public int PaymentsMade { get; set; }
    public int PaymentsMissed { get; set; }
    public DateTime? NextPaymentDate { get; set; }
    public decimal? NextPaymentAmount { get; set; }
    public DateTime? DisbursedAt { get; set; }
    public DateTime CreatedAt { get; set; }
    public DateTime? LastPaymentAt { get; set; }
    public DateTime? DefaultedAt { get; set; }
    public DateTime? PaidOffAt { get; set; }
    public int Version { get; set; }
    public DateTime UpdatedAt { get; set; }
    public string? RiskCategory { get; set; }
    public decimal EstimatedProvision { get; set; }
    public string RateType { get; set; } = "Fixed";
    public decimal Spread { get; set; } = 0;
    public string? ReferenceRateId { get; set; }

    // Mora vigente e historial de atrasos (derivados de los eventos).
    public decimal OverdueAmount { get; set; }
    public DateTime? PastDueSince { get; set; }
    public int MaxDaysPastDue { get; set; }
    public DateTime? LastPastDueAt { get; set; }
    public DateTime? LastCuredAt { get; set; }

    /// <summary>Cómo se recalcula el plan al abonar a capital: ReduceTerm | ReduceInstallment.</summary>
    public string PrepaymentRecalculation { get; set; } = "ReduceTerm";

    // Computed
    [JsonIgnore]
    public decimal TotalOwed => CurrentBalance + AccruedInterest + AccruedPenaltyInterest + TotalFees;
    [JsonIgnore]
    public bool IsPastDue => Status == "PastDue";
}
namespace CreditSystem.Domain.Models.ReadModels;

/// <summary>Una cuota del plan con su estado y montos (derivados de los eventos del préstamo).</summary>
public class LoanInstallmentReadModel
{
    public Guid LoanId { get; set; }
    public int InstallmentNumber { get; set; }
    public DateTime DueDate { get; set; }
    public string Status { get; set; } = "Pending";
    public decimal Scheduled { get; set; }
    public decimal InterestPaid { get; set; }
    public decimal PrincipalPaid { get; set; }
    public decimal InterestDue { get; set; }
    public decimal PrincipalDue { get; set; }
    public decimal LateFeePending { get; set; }
    public decimal PenaltyInterestPending { get; set; }
}

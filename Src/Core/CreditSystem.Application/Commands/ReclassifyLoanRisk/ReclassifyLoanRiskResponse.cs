namespace CreditSystem.Application.Commands.ReclassifyLoanRisk;

public enum ReclassifyLoanRiskOutcome
{
    Reclassified,
    Unchanged,
    NotFound,
    ImprovementNotAllowed
}

public record ReclassifyLoanRiskResponse(ReclassifyLoanRiskOutcome Outcome, string? Message = null)
{
    public bool Success => Outcome is ReclassifyLoanRiskOutcome.Reclassified or ReclassifyLoanRiskOutcome.Unchanged;
}

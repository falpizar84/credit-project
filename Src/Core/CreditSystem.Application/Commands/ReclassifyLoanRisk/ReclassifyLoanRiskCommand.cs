using CreditSystem.Domain.Enums;
using MediatR;

namespace CreditSystem.Application.Commands.ReclassifyLoanRisk;

/// <summary>Reclasificación manual de riesgo por un analista (solo degradación). La decide el aggregate.</summary>
public record ReclassifyLoanRiskCommand : IRequest<ReclassifyLoanRiskResponse>
{
    public Guid LoanId { get; init; }
    public LoanRiskCategory Category { get; init; }
}

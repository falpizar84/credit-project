using FluentValidation;

namespace CreditSystem.Application.Commands.ReclassifyLoanRisk;

public class ReclassifyLoanRiskCommandValidator : AbstractValidator<ReclassifyLoanRiskCommand>
{
    public ReclassifyLoanRiskCommandValidator()
    {
        RuleFor(x => x.LoanId).NotEmpty().WithMessage("Loan ID is required");
        RuleFor(x => x.Category).IsInEnum().WithMessage("Invalid risk category");
    }
}

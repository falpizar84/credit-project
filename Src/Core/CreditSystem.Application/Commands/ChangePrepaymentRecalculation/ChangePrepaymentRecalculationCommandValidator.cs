using FluentValidation;

namespace CreditSystem.Application.Commands.ChangePrepaymentRecalculation;

public class ChangePrepaymentRecalculationCommandValidator : AbstractValidator<ChangePrepaymentRecalculationCommand>
{
    public ChangePrepaymentRecalculationCommandValidator()
    {
        RuleFor(x => x.LoanId).NotEmpty().WithMessage("Loan ID is required");
        RuleFor(x => x.Mode).IsInEnum().WithMessage("Invalid prepayment recalculation mode");
    }
}

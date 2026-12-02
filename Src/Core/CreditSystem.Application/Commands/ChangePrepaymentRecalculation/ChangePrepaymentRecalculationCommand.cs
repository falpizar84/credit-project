using CreditSystem.Domain.Enums;
using MediatR;

namespace CreditSystem.Application.Commands.ChangePrepaymentRecalculation;

/// <summary>El cliente elige cómo se recalcula el plan cuando abona a capital (reducir plazo o reducir cuota).</summary>
public record ChangePrepaymentRecalculationCommand : IRequest<ChangePrepaymentRecalculationResponse>
{
    public Guid LoanId { get; init; }
    public PrepaymentRecalculation Mode { get; init; }
}

public enum ChangePrepaymentRecalculationOutcome
{
    Changed,
    Unchanged,
    NotFound,
    NotAllowed
}

public record ChangePrepaymentRecalculationResponse(ChangePrepaymentRecalculationOutcome Outcome, string? Message = null);

using CreditSystem.Domain.Abstractions;
using CreditSystem.Domain.Exceptions;
using MediatR;

namespace CreditSystem.Application.Commands.ChangePrepaymentRecalculation;

public class ChangePrepaymentRecalculationCommandHandler
    : IRequestHandler<ChangePrepaymentRecalculationCommand, ChangePrepaymentRecalculationResponse>
{
    private readonly ILoanContractRepository _repository;

    public ChangePrepaymentRecalculationCommandHandler(ILoanContractRepository repository)
    {
        _repository = repository;
    }

    public async Task<ChangePrepaymentRecalculationResponse> Handle(
        ChangePrepaymentRecalculationCommand request, CancellationToken cancellationToken)
    {
        var aggregate = await _repository.GetByIdAsync(request.LoanId, cancellationToken);
        if (aggregate == null)
            return new(ChangePrepaymentRecalculationOutcome.NotFound, $"Loan {request.LoanId} not found");

        bool changed;
        try
        {
            changed = aggregate.ChangePrepaymentRecalculation(request.Mode);
        }
        catch (DomainException ex)
        {
            return new(ChangePrepaymentRecalculationOutcome.NotAllowed, ex.Message);
        }

        if (!changed)
            return new(ChangePrepaymentRecalculationOutcome.Unchanged);

        await _repository.SaveAsync(aggregate, cancellationToken);
        return new(ChangePrepaymentRecalculationOutcome.Changed);
    }
}

using CreditSystem.Domain.Abstractions;
using CreditSystem.Domain.Exceptions;
using MediatR;
using Microsoft.Extensions.Logging;

namespace CreditSystem.Application.Commands.ReclassifyLoanRisk;

public class ReclassifyLoanRiskCommandHandler
    : IRequestHandler<ReclassifyLoanRiskCommand, ReclassifyLoanRiskResponse>
{
    private readonly ILoanContractRepository _repository;
    private readonly ILogger<ReclassifyLoanRiskCommandHandler> _logger;

    public ReclassifyLoanRiskCommandHandler(
        ILoanContractRepository repository,
        ILogger<ReclassifyLoanRiskCommandHandler> logger)
    {
        _repository = repository;
        _logger = logger;
    }

    public async Task<ReclassifyLoanRiskResponse> Handle(
        ReclassifyLoanRiskCommand request,
        CancellationToken cancellationToken)
    {
        var aggregate = await _repository.GetByIdAsync(request.LoanId, cancellationToken);
        if (aggregate == null)
            return new ReclassifyLoanRiskResponse(
                ReclassifyLoanRiskOutcome.NotFound, $"Loan {request.LoanId} not found");

        bool changed;
        try
        {
            changed = aggregate.ReclassifyRiskManually(request.Category, aggregate.BusinessDate);
        }
        catch (DomainException ex)
        {
            _logger.LogWarning("Manual risk reclassification rejected for loan {LoanId}: {Error}",
                request.LoanId, ex.Message);
            return new ReclassifyLoanRiskResponse(ReclassifyLoanRiskOutcome.ImprovementNotAllowed, ex.Message);
        }

        if (!changed)
            return new ReclassifyLoanRiskResponse(ReclassifyLoanRiskOutcome.Unchanged);

        await _repository.SaveAsync(aggregate, cancellationToken);
        return new ReclassifyLoanRiskResponse(ReclassifyLoanRiskOutcome.Reclassified);
    }
}

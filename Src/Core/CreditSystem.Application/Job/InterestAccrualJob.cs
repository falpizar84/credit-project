using CreditSystem.Domain.Abstractions;
using CreditSystem.Domain.Abstractions.EventStore;
using CreditSystem.Domain.Abstractions.Services;
using Microsoft.Extensions.Logging;

namespace CreditSystem.Application.Job;

/// <summary>
/// Devengo diario de intereses. D-00: enumera los préstamos desde el event store y es cada aggregate
/// quien decide si le aplica el devengo (estado, saldo y fecha ya devengada).
/// </summary>
public class InterestAccrualJob : IInterestAccrualJob
{
    private readonly IContractStreamCatalog _catalog;
    private readonly ILoanContractRepository _repository;
    private readonly IBusinessDateProvider _businessDate;
    private readonly ILogger<InterestAccrualJob> _logger;

    public InterestAccrualJob(
        IContractStreamCatalog catalog,
        ILoanContractRepository repository,
        IBusinessDateProvider businessDate,
        ILogger<InterestAccrualJob> logger)
    {
        _catalog = catalog;
        _repository = repository;
        _businessDate = businessDate;
        _logger = logger;
    }

    public async Task ExecuteAsync(CancellationToken cancellationToken = default)
    {
        // D-08: la fecha de negocio es la fecha contable, no el reloj del sistema.
        var asOf = (await _businessDate.GetAsync(cancellationToken)).ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc);
        _logger.LogInformation("Starting interest accrual job at {Time}", asOf);

        var accrued = 0;
        var skipped = 0;
        var errors = 0;

        await foreach (var loanId in _catalog.EnumerateAsync(
                           ContractStreamTypes.LoanContract, ct: cancellationToken))
        {
            try
            {
                var aggregate = await _repository.GetByIdAsync(loanId, cancellationToken);
                if (aggregate == null)
                {
                    _logger.LogWarning("Loan {LoanId} not found for interest accrual", loanId);
                    errors++;
                    continue;
                }

                if (!aggregate.TryAccrueInterest(asOf))
                {
                    skipped++;
                    continue;
                }

                await _repository.SaveAsync(aggregate, cancellationToken);
                accrued++;

                _logger.LogDebug("Interest accrued for loan {LoanId}: {Amount}",
                    loanId, aggregate.State.AccruedInterest.Amount);
            }
            catch (Exception ex)
            {
                errors++;
                _logger.LogError(ex, "Failed to accrue interest for loan {LoanId}", loanId);
            }
        }

        _logger.LogInformation(
            "Interest accrual job completed. Accrued: {Accrued}, Skipped: {Skipped}, Errors: {Errors}",
            accrued, skipped, errors);
    }
}

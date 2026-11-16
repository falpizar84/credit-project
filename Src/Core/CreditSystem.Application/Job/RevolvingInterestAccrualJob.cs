using CreditSystem.Domain.Abstractions.EventStore;
using CreditSystem.Domain.Abstractions.Services;
using CreditSystem.Domain.Abstractions.Repositories;
using Microsoft.Extensions.Logging;

namespace CreditSystem.Application.Job;

/// <summary>
/// Devengo diario del crédito revolvente. D-00: enumera las líneas desde el event store y cada aggregate
/// decide si devenga (estado, saldo y fecha ya devengada).
/// </summary>
public class RevolvingInterestAccrualJob : IRevolvingInterestAccrualJob
{
    private readonly IContractStreamCatalog _catalog;
    private readonly IRevolvingCreditRepository _repository;
    private readonly IBusinessDateProvider _businessDate;
    private readonly ILogger<RevolvingInterestAccrualJob> _logger;

    public RevolvingInterestAccrualJob(
        IContractStreamCatalog catalog,
        IRevolvingCreditRepository repository,
        IBusinessDateProvider businessDate,
        ILogger<RevolvingInterestAccrualJob> logger)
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
        _logger.LogInformation("Starting revolving interest accrual job at {Time}", asOf);

        var accrued = 0;
        var skipped = 0;
        var errors = 0;

        await foreach (var creditLineId in _catalog.EnumerateAsync(
                           ContractStreamTypes.RevolvingCredit, ct: cancellationToken))
        {
            try
            {
                var aggregate = await _repository.GetByIdAsync(creditLineId, cancellationToken);
                if (aggregate == null)
                {
                    _logger.LogWarning("Credit line {CreditLineId} not found for interest accrual", creditLineId);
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

                _logger.LogDebug("Interest accrued for credit line {CreditLineId}: {Amount}",
                    creditLineId, aggregate.State.AccruedInterest.Amount);
            }
            catch (Exception ex)
            {
                errors++;
                _logger.LogError(ex, "Failed to accrue interest for credit line {CreditLineId}", creditLineId);
            }
        }

        _logger.LogInformation(
            "Revolving interest accrual job completed. Accrued: {Accrued}, Skipped: {Skipped}, Errors: {Errors}",
            accrued, skipped, errors);
    }
}

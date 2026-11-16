using CreditSystem.Domain.Abstractions;
using CreditSystem.Domain.Abstractions.Services;
using CreditSystem.Domain.Abstractions.EventStore;
using CreditSystem.Domain.Abstractions.Repositories;
using Microsoft.Extensions.Logging;

namespace CreditSystem.Application.Job;

/// <summary>
/// Ajuste de tasa variable. D-00: enumera los préstamos desde el event store; el aggregate indica si admite
/// ajuste (y contra qué tasa de referencia) y decide si la tasa efectivamente cambia.
/// </summary>
public class RateAdjustmentJob : IRateAdjustmentJob
{
    private readonly IContractStreamCatalog _catalog;
    private readonly ILoanContractRepository _repository;
    private readonly IReferenceRateRepository _referenceRateRepository;
    private readonly IBusinessDateProvider _businessDate;
    private readonly ILogger<RateAdjustmentJob> _logger;

    public RateAdjustmentJob(
        IContractStreamCatalog catalog,
        ILoanContractRepository repository,
        IReferenceRateRepository referenceRateRepository,
        IBusinessDateProvider businessDate,
        ILogger<RateAdjustmentJob> logger)
    {
        _catalog = catalog;
        _repository = repository;
        _referenceRateRepository = referenceRateRepository;
        _businessDate = businessDate;
        _logger = logger;
    }

    public async Task ExecuteAsync(CancellationToken cancellationToken = default)
    {
        // D-08: la fecha de negocio es la fecha contable, no el reloj del sistema.
        var asOf = (await _businessDate.GetAsync(cancellationToken)).ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc);
        _logger.LogInformation("Starting rate adjustment job at {Time}", asOf);

        var adjusted = 0;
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
                    _logger.LogWarning("Loan {LoanId} not found in event store — skipping", loanId);
                    errors++;
                    continue;
                }

                var referenceRateId = aggregate.AdjustableReferenceRateId;
                if (referenceRateId is null)
                {
                    skipped++;
                    continue;
                }

                var referenceRate = await _referenceRateRepository.GetCurrentAsync(referenceRateId, cancellationToken);
                if (referenceRate == null)
                {
                    _logger.LogWarning(
                        "Reference rate '{ReferenceRateId}' not found for loan {LoanId} — skipping",
                        referenceRateId, loanId);
                    skipped++;
                    continue;
                }

                var oldRate = aggregate.State.InterestRate.AnnualRate;
                if (!aggregate.TryAdjustRate(referenceRate.CurrentValue, asOf))
                {
                    _logger.LogDebug("Loan {LoanId}: rate unchanged (still {Rate}%)", loanId, oldRate);
                    skipped++;
                    continue;
                }

                await _repository.SaveAsync(aggregate, cancellationToken);

                _logger.LogInformation(
                    "Loan {LoanId}: rate adjusted from {OldRate}% to {NewRate}% (ref: {RefId} = {RefVal}%)",
                    loanId, oldRate, aggregate.State.InterestRate.AnnualRate,
                    referenceRateId, referenceRate.CurrentValue);

                adjusted++;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error adjusting rate for loan {LoanId}", loanId);
                errors++;
            }
        }

        _logger.LogInformation(
            "Rate adjustment job complete. Adjusted: {Adjusted}, Skipped: {Skipped}, Errors: {Errors}",
            adjusted, skipped, errors);
    }
}

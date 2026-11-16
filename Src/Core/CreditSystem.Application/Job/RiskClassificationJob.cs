using CreditSystem.Domain.Abstractions;
using CreditSystem.Domain.Abstractions.Services;
using CreditSystem.Domain.Abstractions.EventStore;
using CreditSystem.Domain.Services;
using Microsoft.Extensions.Logging;

namespace CreditSystem.Application.Job;

/// <summary>
/// Clasificación diaria de riesgo (SUGEF 1-05). D-00: enumera los préstamos desde el event store y es cada
/// aggregate quien decide si le aplica y si la categoría cambia; el read model se actualiza solo por proyección.
/// </summary>
public class RiskClassificationJob : IRiskClassificationJob
{
    private readonly IContractStreamCatalog _catalog;
    private readonly ILoanContractRepository _repository;
    private readonly RiskClassificationService _classifier;
    private readonly IBusinessDateProvider _businessDate;
    private readonly ILogger<RiskClassificationJob> _logger;

    public RiskClassificationJob(
        IContractStreamCatalog catalog,
        ILoanContractRepository repository,
        RiskClassificationService classifier,
        IBusinessDateProvider businessDate,
        ILogger<RiskClassificationJob> logger)
    {
        _catalog = catalog;
        _repository = repository;
        _classifier = classifier;
        _businessDate = businessDate;
        _logger = logger;
    }

    public async Task ExecuteAsync(CancellationToken cancellationToken = default)
    {
        // D-08: la fecha de negocio es la fecha contable, no el reloj del sistema.
        var asOf = (await _businessDate.GetAsync(cancellationToken)).ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc);
        _logger.LogInformation("Starting risk classification job at {Time}", asOf);

        var changed = 0;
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
                    _logger.LogWarning("Loan {LoanId} not found for risk classification", loanId);
                    errors++;
                    continue;
                }

                if (!aggregate.ClassifyRisk(asOf, _classifier))
                {
                    skipped++;
                    continue;
                }

                await _repository.SaveAsync(aggregate, cancellationToken);

                _logger.LogInformation(
                    "Loan {LoanId} reclassified to {Category} (provision: {Provision:N2})",
                    loanId, aggregate.State.RiskCategory, aggregate.State.EstimatedProvision);

                changed++;
            }
            catch (Exception ex)
            {
                errors++;
                _logger.LogError(ex, "Failed to classify loan {LoanId}", loanId);
            }
        }

        _logger.LogInformation(
            "Risk classification job completed. Changed: {Changed}, Skipped: {Skipped}, Errors: {Errors}",
            changed, skipped, errors);
    }
}

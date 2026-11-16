using CreditSystem.Domain.Abstractions.EventStore;
using CreditSystem.Domain.Abstractions.Services;
using CreditSystem.Domain.Abstractions.Repositories;
using Microsoft.Extensions.Logging;

namespace CreditSystem.Application.Job;

/// <summary>
/// Generación de estados de cuenta del revolvente. D-00: enumera las líneas desde el event store y cada
/// aggregate decide si su fecha de corte ya llegó.
/// </summary>
public class StatementGenerationJob : IStatementGenerationJob
{
    private readonly IContractStreamCatalog _catalog;
    private readonly IRevolvingCreditRepository _repository;
    private readonly IBusinessDateProvider _businessDate;
    private readonly ILogger<StatementGenerationJob> _logger;

    public StatementGenerationJob(
        IContractStreamCatalog catalog,
        IRevolvingCreditRepository repository,
        IBusinessDateProvider businessDate,
        ILogger<StatementGenerationJob> logger)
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
        _logger.LogInformation("Starting statement generation job at {Time}", asOf);

        var generated = 0;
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
                    _logger.LogWarning("Credit line {CreditLineId} not found for statement generation", creditLineId);
                    errors++;
                    continue;
                }

                if (!aggregate.TryGenerateStatement(asOf))
                {
                    skipped++;
                    continue;
                }

                await _repository.SaveAsync(aggregate, cancellationToken);
                generated++;

                _logger.LogInformation(
                    "Statement generated for credit line {CreditLineId}. Due date: {DueDate}",
                    creditLineId, aggregate.State.PaymentDueDate);
            }
            catch (Exception ex)
            {
                errors++;
                _logger.LogError(ex, "Failed to generate statement for credit line {CreditLineId}", creditLineId);
            }
        }

        _logger.LogInformation(
            "Statement generation job completed. Generated: {Generated}, Skipped: {Skipped}, Errors: {Errors}",
            generated, skipped, errors);
    }
}

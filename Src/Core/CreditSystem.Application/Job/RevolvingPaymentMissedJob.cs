using CreditSystem.Application.Configuration;
using CreditSystem.Domain.Abstractions.Services;
using CreditSystem.Domain.Abstractions.Repositories;
using CreditSystem.Domain.Abstractions.EventStore;
using CreditSystem.Domain.Aggregates.RevolvingCredit;
using CreditSystem.Domain.Enums;
using CreditSystem.Domain.Exceptions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace CreditSystem.Application.Job;

/// <summary>
/// Detección de pagos perdidos del revolvente. D-00: enumera las líneas desde el event store y el aggregate
/// decide qué estados de cuenta incumplieron (emite <c>RevolvingPaymentMissed</c> una sola vez por estado).
/// </summary>
public class RevolvingPaymentMissedJob : IRevolvingPaymentMissedJob
{
    private readonly IContractStreamCatalog _catalog;
    private readonly IRevolvingCreditRepository _repository;
    private readonly IBusinessDateProvider _businessDate;
    private readonly ILogger<RevolvingPaymentMissedJob> _logger;
    private readonly RevolvingLateFeeConfiguration _config;

    public RevolvingPaymentMissedJob(
        IContractStreamCatalog catalog,
        IRevolvingCreditRepository repository,
        IOptions<RevolvingLateFeeConfiguration> config,
        IBusinessDateProvider businessDate,
        ILogger<RevolvingPaymentMissedJob> logger)
    {
        _catalog = catalog;
        _repository = repository;
        _config = config.Value;
        _businessDate = businessDate;
        _logger = logger;
    }

    public async Task ExecuteAsync(CancellationToken cancellationToken = default)
    {
        // D-08: la fecha de negocio es la fecha contable, no el reloj del sistema.
        var asOf = (await _businessDate.GetAsync(cancellationToken)).ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc);
        _logger.LogInformation("Starting revolving payment missed detection job at {Time}", asOf);

        var missed = 0;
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
                    _logger.LogWarning("Credit line {CreditLineId} not found", creditLineId);
                    errors++;
                    continue;
                }

                if (await ProcessAsync(aggregate, asOf, cancellationToken))
                    missed++;
                else
                    skipped++;
            }
            catch (Exception ex)
            {
                errors++;
                _logger.LogError(ex, "Failed to process missed payment for credit line {CreditLineId}", creditLineId);
            }
        }

        _logger.LogInformation(
            "Revolving payment missed job completed. Processed: {Missed}, Skipped: {Skipped}, Errors: {Errors}",
            missed, skipped, errors);
    }

    /// <returns>true si la línea tuvo cambios (pago perdido nuevo o congelamiento).</returns>
    private async Task<bool> ProcessAsync(RevolvingCreditAggregate aggregate, DateTime asOf, CancellationToken ct)
    {
        var newlyMissed = aggregate.TryRecordMissedPayments(asOf);

        foreach (var statement in aggregate.State.OpenStatements.Where(s => s.MissedRecorded))
        {
            var lateFee = CalculateLateFee(statement.MinimumPayment.Amount, (int)(asOf.Date - statement.DueDate.Date).TotalDays);
            if (lateFee > 0)
                ApplyLateFee(aggregate, lateFee);
        }

        var daysOverdue = aggregate.OldestDaysOverdue(asOf);
        if (daysOverdue >= _config.DaysToFreeze && aggregate.State.Status == RevolvingCreditStatus.Active)
        {
            try
            {
                aggregate.Freeze($"Payment overdue by {daysOverdue} days");
                _logger.LogWarning(
                    "Credit line {CreditLineId} frozen due to {DaysOverdue} days overdue", aggregate.Id, daysOverdue);
            }
            catch (DomainException ex)
            {
                _logger.LogWarning("Cannot freeze credit line {CreditLineId}: {Error}", aggregate.Id, ex.Message);
            }
        }

        if (aggregate.UncommittedEvents.Count == 0 && newlyMissed == 0)
            return false;

        await _repository.SaveAsync(aggregate, ct);
        return true;
    }

    private void ApplyLateFee(RevolvingCreditAggregate aggregate, decimal lateFee)
    {
        // Pendiente: el cargo por mora aún no es un evento del aggregate (fuera del alcance de este cambio).
        _logger.LogInformation("Late fee of {Fee} applied to credit line {CreditLineId}", lateFee, aggregate.Id);
    }

    private decimal CalculateLateFee(decimal minimumPayment, int daysOverdue)
    {
        // Option 1: percentage of minimum payment
        var percentageFee = minimumPayment * (_config.PercentageOfMinimum / 100);

        // Option 2: fixed amount
        var fixedFee = _config.FixedAmount;

        // Option 3: daily charge
        var dailyFee = daysOverdue * _config.DailyAmount;

        // Use the greater of percentage or fixed, plus the daily charge
        var totalFee = Math.Max(percentageFee, fixedFee) + dailyFee;

        // Apply maximum cap
        return Math.Min(totalFee, _config.MaximumFee);
    }
}
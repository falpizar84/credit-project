using CreditSystem.Application.Configuration;
using CreditSystem.Domain.Abstractions.Services;
using CreditSystem.Domain.Abstractions;
using CreditSystem.Domain.Abstractions.EventStore;
using CreditSystem.Domain.Abstractions.Repositories;
using CreditSystem.Domain.Aggregates.LoanContract;
using CreditSystem.Domain.Exceptions;
using CreditSystem.Domain.Models;
using CreditSystem.Domain.ValueObjects;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace CreditSystem.Application.Job;

public class PaymentMissedJob : IPaymentMissedJob
{
    private readonly IContractStreamCatalog _catalog;
    private readonly ILoanContractRepository _repository;
    private readonly ILogger<PaymentMissedJob> _logger;
    private readonly LateFeeConfiguration _lateFeeConfig;
    private readonly IUnderwritingPolicyRepository _policyRepository;
    private readonly IBusinessDateProvider _businessDate;

    public PaymentMissedJob(
        IContractStreamCatalog catalog,
        ILoanContractRepository repository,
        IOptions<LateFeeConfiguration> lateFeeConfig,
        ILogger<PaymentMissedJob> logger,
        IUnderwritingPolicyRepository policyRepository,
        IBusinessDateProvider businessDate)
    {
        _catalog = catalog;
        _businessDate = businessDate;
        _repository = repository;
        _lateFeeConfig = lateFeeConfig.Value;
        _logger = logger;
        _policyRepository = policyRepository;
    }

    public async Task ExecuteAsync(CancellationToken cancellationToken = default)
    {
        // D-08: la fecha de negocio es la fecha contable, no el reloj del sistema.
        var asOf = (await _businessDate.GetAsync(cancellationToken)).ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc);
        _logger.LogInformation("Starting payment missed detection job at {Time}", asOf);

        var policy = await _policyRepository.GetActiveAsync(cancellationToken);

        var recorded = 0;
        var skipped = 0;
        var errors = 0;

        // D-00: los préstamos se enumeran desde el event store; la cuota vencida la determina el aggregate.
        await foreach (var loanId in _catalog.EnumerateAsync(
                           ContractStreamTypes.LoanContract, ct: cancellationToken))
        {
            try
            {
                if (await ProcessLoanAsync(loanId, policy, asOf, cancellationToken))
                    recorded++;
                else
                    skipped++;
            }
            catch (Exception ex)
            {
                errors++;
                _logger.LogError(ex, "Failed to process overdue payment for loan {LoanId}", loanId);
            }
        }

        _logger.LogInformation(
            "Payment missed job completed. Recorded: {Recorded}, Skipped: {Skipped}, Errors: {Errors}",
            recorded, skipped, errors);
    }

    private async Task<bool> ProcessLoanAsync(
        Guid loanId,
        UnderwritingPolicy policy,
        DateTime asOf,
        CancellationToken cancellationToken)
    {
        var aggregate = await _repository.GetByIdAsync(loanId, cancellationToken);

        if (aggregate == null)
        {
            _logger.LogWarning("Loan {LoanId} not found for overdue processing", loanId);
            return false;
        }

        var overdue = aggregate.GetOverdueInstallment(asOf);
        if (overdue is null)
            return false;

        // Grace period guard: skip if not yet past the grace window
        if (overdue.DaysOverdue <= policy.GracePeriodDays)
        {
            _logger.LogDebug(
                "Loan {LoanId} is within grace period ({DaysOverdue} days overdue, grace = {Grace}). Skipping.",
                loanId, overdue.DaysOverdue, policy.GracePeriodDays);
            return false;
        }

        var currency = overdue.AmountDue.Currency;
        var lateFee = CalculateLateFee(overdue);

        // Penalty interest: principal × (penaltyRate/100/365) × daysOverdue
        var penaltyInterest = Money.Zero(currency);
        if (policy.PenaltyRate > 0)
        {
            var overduePrincipal = aggregate.State.CurrentBalance.Amount;
            var penaltyAmount = overduePrincipal * (policy.PenaltyRate / 100m / 365m) * overdue.DaysOverdue;
            penaltyInterest = new Money(penaltyAmount, currency);
        }

        try
        {
            aggregate.RecordMissedPayment(
                overdue.PaymentNumber,
                overdue.DueDate,
                lateFee,
                policy.AutoDefaultThresholdDays,
                penaltyInterest);
        }
        catch (DomainException ex)
        {
            _logger.LogWarning(
                "Cannot record missed payment for loan {LoanId}: {Error}",
                loanId, ex.Message);
            return false;
        }

        await _repository.SaveAsync(aggregate, cancellationToken);

        _logger.LogInformation(
            "Recorded missed payment #{PaymentNumber} for loan {LoanId}. Days overdue: {DaysOverdue}, Late fee: {LateFee}, Penalty interest: {PenaltyInterest}",
            overdue.PaymentNumber,
            loanId,
            overdue.DaysOverdue,
            lateFee.Amount,
            penaltyInterest.Amount);

        return true;
    }

    private Money CalculateLateFee(OverdueInstallment loan)
    {
        // Option 1: percentage of payment
        var percentageFee = loan.AmountDue.Amount * (_lateFeeConfig.PercentageOfPayment / 100);

        // Option 2: fixed amount
        var fixedFee = _lateFeeConfig.FixedAmount;

        // Option 3: daily charge
        var dailyFee = loan.DaysOverdue * _lateFeeConfig.DailyAmount;

        // Use the greater of percentage or fixed, plus the daily charge
        var baseFee = Math.Max(percentageFee, fixedFee);
        var totalFee = baseFee + dailyFee;

        // Apply maximum cap
        var cappedFee = Math.Min(totalFee, _lateFeeConfig.MaximumFee);

        return new Money(cappedFee, loan.AmountDue.Currency);
    }
}

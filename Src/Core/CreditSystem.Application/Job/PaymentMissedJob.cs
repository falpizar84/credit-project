using CreditSystem.Domain.Abstractions.Services;
using CreditSystem.Domain.Abstractions;
using CreditSystem.Domain.Abstractions.EventStore;
using CreditSystem.Domain.Abstractions.Repositories;
using CreditSystem.Domain.Models;
using Microsoft.Extensions.Logging;

namespace CreditSystem.Application.Job;

/// <summary>
/// Proceso diario de mora de préstamos. D-00: enumera los streams en <c>event_streams</c> y el aggregate decide
/// qué aplica (vencimiento de cuotas, cargos tras la gracia, interés moratorio diario, default por antigüedad).
/// La política (gracia, tasa moratoria, cargo fijo, umbral de default) es la del producto del préstamo.
/// Idempotente por fecha contable (D-08).
/// </summary>
public class PaymentMissedJob : IPaymentMissedJob
{
    private readonly IContractStreamCatalog _catalog;
    private readonly ILoanContractRepository _repository;
    private readonly ILogger<PaymentMissedJob> _logger;
    private readonly IUnderwritingPolicyRepository _policyRepository;
    private readonly ICreditProductRepository _productRepository;
    private readonly IBusinessDateProvider _businessDate;

    public PaymentMissedJob(
        IContractStreamCatalog catalog,
        ILoanContractRepository repository,
        ILogger<PaymentMissedJob> logger,
        IUnderwritingPolicyRepository policyRepository,
        ICreditProductRepository productRepository,
        IBusinessDateProvider businessDate)
    {
        _catalog = catalog;
        _businessDate = businessDate;
        _repository = repository;
        _logger = logger;
        _policyRepository = policyRepository;
        _productRepository = productRepository;
    }

    public async Task ExecuteAsync(CancellationToken cancellationToken = default)
    {
        // D-08: la fecha de negocio es la fecha contable, no el reloj del sistema.
        var asOf = (await _businessDate.GetAsync(cancellationToken)).ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc);
        _logger.LogInformation("Starting delinquency job for accounting date {Date}", asOf);

        var policies = new Dictionary<string, UnderwritingPolicy>();
        var changed = 0;
        var skipped = 0;
        var errors = 0;

        await foreach (var loanId in _catalog.EnumerateAsync(
                           ContractStreamTypes.LoanContract, ct: cancellationToken))
        {
            try
            {
                if (await ProcessLoanAsync(loanId, asOf, policies, cancellationToken))
                    changed++;
                else
                    skipped++;
            }
            catch (Exception ex)
            {
                errors++;
                _logger.LogError(ex, "Failed to process delinquency for loan {LoanId}", loanId);
            }
        }

        _logger.LogInformation(
            "Delinquency job completed. Changed: {Changed}, Skipped: {Skipped}, Errors: {Errors}",
            changed, skipped, errors);
    }

    private async Task<bool> ProcessLoanAsync(
        Guid loanId,
        DateTime asOf,
        Dictionary<string, UnderwritingPolicy> policies,
        CancellationToken cancellationToken)
    {
        var aggregate = await _repository.GetByIdAsync(loanId, cancellationToken);
        if (aggregate == null)
        {
            _logger.LogWarning("Loan {LoanId} not found for delinquency processing", loanId);
            return false;
        }

        var policy = await ResolvePolicyAsync(aggregate.State.ProductId, policies, cancellationToken);

        var changed = aggregate.ProcessDelinquency(
            asOf, policy.GracePeriodDays, policy.PenaltyRate, policy.LateFeeAmount, policy.AutoDefaultThresholdDays);
        if (!changed)
            return false;

        await _repository.SaveAsync(aggregate, cancellationToken);

        _logger.LogInformation(
            "Delinquency processed for loan {LoanId}: status {Status}, days past due {Days}",
            loanId, aggregate.State.Status, aggregate.DaysPastDue(asOf));
        return true;
    }

    /// <summary>Política del producto del préstamo (o la "default" si no tiene producto), con caché por corrida.</summary>
    private async Task<UnderwritingPolicy> ResolvePolicyAsync(
        Guid? productId, Dictionary<string, UnderwritingPolicy> cache, CancellationToken ct)
    {
        var policyId = "default";
        if (productId is { } id)
        {
            var product = await _productRepository.GetByIdAsync(id, ct);
            if (product is not null) policyId = product.UnderwritingPolicyId;
        }

        if (cache.TryGetValue(policyId, out var cached))
            return cached;

        var policy = policyId == "default"
            ? await _policyRepository.GetActiveAsync(ct)
            : await _policyRepository.GetByIdAsync(policyId, ct) ?? await _policyRepository.GetActiveAsync(ct);
        cache[policyId] = policy;
        return policy;
    }
}

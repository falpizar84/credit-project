using CreditSystem.Domain.Abstractions.Services;
using CreditSystem.Domain.Abstractions;
using CreditSystem.Domain.Abstractions.EventStore;
using CreditSystem.Domain.Abstractions.Repositories;
using CreditSystem.Domain.Aggregates.LoanContract;
using CreditSystem.Domain.Entities;
using CreditSystem.Domain.Enums;
using CreditSystem.Domain.Rules;
using CreditSystem.Domain.Services.Amortization;
using CreditSystem.Domain.ValueObjects;
using MediatR;
using Microsoft.Extensions.Logging;
using DomainRateType = CreditSystem.Domain.Enums.RateType;

namespace CreditSystem.Application.Commands.CreateContract;

public class CreateContractCommandHandler : IRequestHandler<CreateContractCommand, CreateContractResponse>
{
    private readonly ILoanContractRepository _repository;
    private readonly ICustomerReadRepository _customerService;
    private readonly ICooperativeMemberRepository _memberRepository;
    private readonly ICreditProductRepository _productRepository;
    private readonly ILoanGuaranteeRepository _guaranteeRepository;
    private readonly IContractStreamCatalog _streamCatalog;
    private readonly ContractEngine _contractEngine;
    private readonly IUnderwritingPolicyRepository _policyRepository;
    private readonly IAmortizationCalculatorFactory _calculatorFactory;
    private readonly IReferenceRateRepository _referenceRateRepository;
    private readonly ILogger<CreateContractCommandHandler> _logger;
    private readonly IBusinessDateProvider? _businessDate;

    public CreateContractCommandHandler(
        ILoanContractRepository repository,
        ICustomerReadRepository customerService,
        ICooperativeMemberRepository memberRepository,
        ICreditProductRepository productRepository,
        ILoanGuaranteeRepository guaranteeRepository,
        IContractStreamCatalog streamCatalog,
        ContractEngine contractEngine,
        IUnderwritingPolicyRepository policyRepository,
        IAmortizationCalculatorFactory calculatorFactory,
        IReferenceRateRepository referenceRateRepository,
        ILogger<CreateContractCommandHandler> logger,
        IBusinessDateProvider? businessDate = null)
    {
        _businessDate = businessDate;
        _repository = repository;
        _customerService = customerService;
        _memberRepository = memberRepository;
        _productRepository = productRepository;
        _guaranteeRepository = guaranteeRepository;
        _streamCatalog = streamCatalog;
        _contractEngine = contractEngine;
        _policyRepository = policyRepository;
        _calculatorFactory = calculatorFactory;
        _referenceRateRepository = referenceRateRepository;
        _logger = logger;
    }

    public async Task<CreateContractResponse> Handle(
        CreateContractCommand request, 
        CancellationToken cancellationToken)
    {
        var customer = await _customerService.GetByExternalIdAsync(
            request.ExternalCustomerId,
            cancellationToken);

        if (customer == null)
        {
            _logger.LogWarning("Customer not found for external ID {ExternalId}", request.ExternalCustomerId);
            return CreateContractResponse.Failed($"Customer with external ID {request.ExternalCustomerId} not found");
        }

        // Resolver producto de crédito
        var product = await _productRepository.GetByIdAsync(request.ProductId, cancellationToken);

        if (product == null)
        {
            _logger.LogWarning("Credit product not found: {ProductId}", request.ProductId);
            return CreateContractResponse.Failed("Credit product not found");
        }

        if (product.Status != ProductStatus.Active)
        {
            _logger.LogWarning("Credit product {ProductId} is not active", request.ProductId);
            return CreateContractResponse.Failed("Credit product is not active");
        }

        // Cargar la política de underwriting del producto
        var policy = await _policyRepository.GetByIdAsync(product.UnderwritingPolicyId, cancellationToken);
        if (policy == null)
        {
            _logger.LogWarning("Underwriting policy '{PolicyId}' referenced by product {ProductId} not found",
                product.UnderwritingPolicyId, product.Id);
            return CreateContractResponse.Failed(
                $"Underwriting policy '{product.UnderwritingPolicyId}' not found. Contact an administrator.");
        }

        // Resolver membresía cooperativa
        var member = await _memberRepository.GetByExternalIdAsync(request.ExternalCustomerId, cancellationToken);

        if (member == null && policy.RequireActiveMembership)
        {
            _logger.LogWarning("Applicant {ExternalId} is not a registered cooperative member", request.ExternalCustomerId);
            return CreateContractResponse.Failed("Applicant is not a registered cooperative member");
        }

        // D-00: el estado de cada préstamo se rehidrata desde sus eventos; ninguna proyección decide.
        var hasActiveLoans = false;
        foreach (var streamId in await _streamCatalog.GetLoanStreamIdsByCustomerAsync(customer.Id, cancellationToken))
        {
            var existing = await _repository.GetByIdAsync(streamId, cancellationToken);
            if (existing?.State.CountsAsActiveLoan == true)
            {
                hasActiveLoans = true;
                break;
            }
        }

        // Calcular colateral efectivo desde garantías provistas
        Money? effectiveCollateral = null;
        if (request.Guarantees != null && request.Guarantees.Count > 0)
        {
            var totalCoverage = request.Guarantees.Sum(g => g.AppraisalValue * g.CoverageRate);
            effectiveCollateral = new Money(totalCoverage, request.Currency);
        }

        // 2. Evaluar reglas del motor
        var evaluationContext = new ContractEvaluationContext
        {
            Customer = customer,
            RequestedAmount = new Money(request.Amount, request.Currency),
            TermMonths = request.TermMonths,
            CollateralValue = effectiveCollateral,
            CreditScore = customer.CreditScore,
            MonthlyIncome = customer.MonthlyIncome.HasValue ? new Money(customer.MonthlyIncome.Value, request.Currency) : null,
            MonthlyDebt = customer.MonthlyDebt.HasValue ? new Money(customer.MonthlyDebt.Value, request.Currency) : null,
            HasActiveLoans = hasActiveLoans,
            MemberSharesAmount = member?.State.Shares.TotalAmount,
            IsActiveMember = member != null ? member.State.Status == MemberStatus.Active : null,
            Product = product,
            Policy = policy
        };

        var effectiveBaseRate = product.Rates.BaseInterestRate ?? policy.BaseInterestRate;
        var evaluation = await _contractEngine.EvaluateAsync(evaluationContext, effectiveBaseRate, cancellationToken);

        foreach (var result in evaluation.Results)
        {
            _logger.LogInformation(
                "Rule {Rule} evaluated: Passed={Passed}, Message={Message}",
                result.RuleName, result.Passed, result.Message);
        }

        if (!evaluation.Approved)
        {
            _logger.LogInformation(
                "Contract rejected for customer {CustomerId}. Reasons: {Reasons}",
                customer.Id,
                string.Join(", ", evaluation.Results.Where(r => !r.Passed).Select(r => r.Message)));

            return CreateContractResponse.Rejected(evaluation.Results);
        }

        _logger.LogInformation(
            "Contract approved for customer {CustomerId}. Final rate: {Rate}%, Rules evaluated: {Count}",
            customer.Id, evaluation.InterestRate, evaluation.Results.Count);

        var calculator = _calculatorFactory.GetCalculator(request.AmortizationMethod);

        // 3. Crear el Aggregate
        var principal = new Money(request.Amount, request.Currency);

        InterestRate interestRate;
        if (request.RateType == "Variable" && request.ReferenceRateId != null && request.Spread.HasValue)
        {
            var referenceRate = await _referenceRateRepository.GetCurrentAsync(
                request.ReferenceRateId, cancellationToken);

            if (referenceRate == null)
                return CreateContractResponse.Failed($"Reference rate '{request.ReferenceRateId}' not found");

            var effectiveRate = referenceRate.CurrentValue + request.Spread.Value;
            interestRate = new InterestRate(effectiveRate, DomainRateType.Variable, request.Spread.Value, request.ReferenceRateId);
        }
        else
        {
            interestRate = new InterestRate(evaluation.InterestRate);
        }

        var effectiveOriginationFeeRate = product.OriginationFeeRate ?? policy.OriginationFeeRate;
        var originationFee = new Money(request.Amount * effectiveOriginationFeeRate / 100m, request.Currency);

        // D-08: el calendario de pagos arranca en la fecha contable, no en el reloj del sistema.
        DateTime? businessDate = _businessDate is null
            ? null
            : (await _businessDate.GetAsync(cancellationToken)).ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc);

        var aggregate = LoanContractAggregate.Create(
            customerId: customer.Id,  // ID local, no el del CRM
            principal: principal,
            rate: interestRate,
            termMonths: request.TermMonths,
            amortizationMethod: request.AmortizationMethod,
            calculator: calculator,
            evaluationMetadata: new Dictionary<string, object>
            {
                ["ExternalCustomerId"] = request.ExternalCustomerId,
                ["CollateralValue"] = effectiveCollateral?.Amount ?? 0,
                ["EvaluationResults"] = evaluation.Results
            },
            originationFee: originationFee,
            productId: request.ProductId,
            businessDate: businessDate,
            prepaymentRecalculation: request.PrepaymentRecalculation
        );

        await _repository.SaveAsync(aggregate, cancellationToken);

        // Persistir garantías si el contrato fue aprobado
        if (request.Guarantees != null && request.Guarantees.Count > 0)
        {
            foreach (var input in request.Guarantees)
            {
                var guarantee = new LoanGuarantee(
                    Guid.NewGuid(),
                    aggregate.Id,
                    input.Type,
                    input.Description,
                    new GuaranteeValuation(input.AppraisalValue, input.CoverageRate));

                try
                {
                    await _guaranteeRepository.InsertAsync(guarantee, cancellationToken);
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex,
                        "Failed to persist guarantee for contract {ContractId}. Guarantee type: {Type}",
                        aggregate.Id, input.Type);
                }
            }
        }

        _logger.LogInformation(
            "Contract {ContractId} created for customer {CustomerId} with rate {Rate}%",
            aggregate.Id, customer.Id, evaluation.InterestRate);

        return CreateContractResponse.Approved(
            aggregate.Id, 
            evaluation.InterestRate, 
            evaluation.Results);
    }
}
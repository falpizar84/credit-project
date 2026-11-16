using CreditSystem.Application.Job;
using CreditSystem.Domain.Abstractions;
using CreditSystem.Domain.Abstractions.EventStore;
using CreditSystem.Domain.Aggregates.LoanContract;
using CreditSystem.Domain.Aggregates.LoanContract.Events;
using CreditSystem.Domain.Enums;
using CreditSystem.Domain.Services;
using CreditSystem.Domain.Services.Amortization;
using CreditSystem.Domain.ValueObjects;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;

namespace CreditSystem.Tests.Application.Jobs;

public class RiskClassificationJobTests
{
    private readonly IContractStreamCatalog _catalog = Substitute.For<IContractStreamCatalog>();
    private readonly ILoanContractRepository _repository = Substitute.For<ILoanContractRepository>();
    private readonly RiskClassificationService _classifier = new();

    private RiskClassificationJob CreateJob() =>
        new(_catalog, _repository, _classifier, new FixedTimeProvider(DateTime.UtcNow), NullLogger<RiskClassificationJob>.Instance);

    private static LoanContractAggregate ActiveLoan()
    {
        var loan = LoanContractAggregate.Create(
            Guid.NewGuid(), new Money(10_000m, "USD"), new InterestRate(12m, RateType.Fixed, 0m, null),
            12, AmortizationMethod.French, new FrenchAmortizationCalculator(), new Dictionary<string, object>());
        loan.Disburse("Transfer", "CR1");
        loan.ConfirmDisbursement("test");
        loan.ClearUncommittedEvents();
        return loan;
    }

    private void CatalogReturns(params Guid[] ids) =>
        _catalog.GetStreamIdsAsync(ContractStreamTypes.LoanContract, Arg.Any<Guid?>(), Arg.Any<int>(), Arg.Any<CancellationToken>())
            .Returns(call => call.ArgAt<Guid?>(1) is null
                ? (IReadOnlyList<Guid>)ids.ToList()
                : Array.Empty<Guid>());

    [Fact]
    public async Task ExecuteAsync_LoanWithoutCategory_IsClassifiedAndSaved()
    {
        // Préstamo recién activado: nunca clasificado, aún no vencido → A1 (primera clasificación)
        var loan = ActiveLoan();
        CatalogReturns(loan.Id);
        _repository.GetByIdAsync(loan.Id, Arg.Any<CancellationToken>()).Returns(loan);

        await CreateJob().ExecuteAsync();

        await _repository.Received(1).SaveAsync(loan, Arg.Any<CancellationToken>());
        loan.UncommittedEvents.OfType<LoanRiskCategoryChanged>().Should().ContainSingle()
            .Which.PreviousCategory.Should().BeNull();
    }

    [Fact]
    public async Task ExecuteAsync_LoanAlreadyClassifiedWithSameCategory_IsNotSaved()
    {
        var loan = ActiveLoan();
        loan.ClassifyRisk(DateTime.UtcNow, _classifier);
        loan.ClearUncommittedEvents();
        CatalogReturns(loan.Id);
        _repository.GetByIdAsync(loan.Id, Arg.Any<CancellationToken>()).Returns(loan);

        await CreateJob().ExecuteAsync();

        await _repository.DidNotReceive().SaveAsync(Arg.Any<LoanContractAggregate>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task ExecuteAsync_LoanNotEligible_IsIgnoredByTheAggregate()
    {
        // Aprobado sin desembolsar: el aggregate lo ignora, el job no guarda
        var approved = LoanContractAggregate.Create(
            Guid.NewGuid(), new Money(10_000m, "USD"), new InterestRate(12m, RateType.Fixed, 0m, null),
            12, AmortizationMethod.French, new FrenchAmortizationCalculator(), new Dictionary<string, object>());
        approved.ClearUncommittedEvents();
        CatalogReturns(approved.Id);
        _repository.GetByIdAsync(approved.Id, Arg.Any<CancellationToken>()).Returns(approved);

        await CreateJob().ExecuteAsync();

        await _repository.DidNotReceive().SaveAsync(Arg.Any<LoanContractAggregate>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task ExecuteAsync_LoanMissingFromAnyProjection_IsStillProcessed()
    {
        // D-00: el job solo depende del catálogo del event store y del repositorio de aggregates.
        var loan = ActiveLoan();
        CatalogReturns(loan.Id);
        _repository.GetByIdAsync(loan.Id, Arg.Any<CancellationToken>()).Returns(loan);

        await CreateJob().ExecuteAsync();

        await _repository.Received(1).GetByIdAsync(loan.Id, Arg.Any<CancellationToken>());
        await _repository.Received(1).SaveAsync(loan, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task ExecuteAsync_ErrorInOneLoan_DoesNotStopTheRun()
    {
        var failing = Guid.NewGuid();
        var good = ActiveLoan();
        CatalogReturns(failing, good.Id);
        _repository.GetByIdAsync(failing, Arg.Any<CancellationToken>())
            .Returns<LoanContractAggregate?>(_ => throw new InvalidOperationException("boom"));
        _repository.GetByIdAsync(good.Id, Arg.Any<CancellationToken>()).Returns(good);

        await CreateJob().ExecuteAsync();

        await _repository.Received(1).SaveAsync(good, Arg.Any<CancellationToken>());
    }
}

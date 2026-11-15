using CreditSystem.Application.Job;
using CreditSystem.Domain.Abstractions;
using CreditSystem.Domain.Abstractions.EventStore;
using CreditSystem.Domain.Aggregates.LoanContract;
using CreditSystem.Domain.Aggregates.LoanContract.Events;
using CreditSystem.Domain.Enums;
using CreditSystem.Domain.Services.Amortization;
using CreditSystem.Domain.ValueObjects;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;

namespace CreditSystem.Tests.Application.Jobs;

public class InterestAccrualJobTests
{
    private readonly ILoanContractRepository _repository = Substitute.For<ILoanContractRepository>();

    private InterestAccrualJob CreateJob(IContractStreamCatalog catalog, FixedTimeProvider time) =>
        new(catalog, _repository, time, NullLogger<InterestAccrualJob>.Instance);

    [Fact]
    public async Task ExecuteAsync_ActiveLoan_AccruesAndSaves()
    {
        var loan = JobTestSupport.ActiveLoan();
        var time = new FixedTimeProvider(loan.State.DisbursedAt!.Value.Date.AddDays(3));
        _repository.GetByIdAsync(loan.Id, Arg.Any<CancellationToken>()).Returns(loan);

        await CreateJob(JobTestSupport.CatalogReturning(ContractStreamTypes.LoanContract, loan.Id), time).ExecuteAsync();

        await _repository.Received(1).SaveAsync(loan, Arg.Any<CancellationToken>());
        loan.UncommittedEvents.OfType<InterestAccrued>().Should().ContainSingle();
    }

    [Fact]
    public async Task ExecuteAsync_SecondRunSameDay_DoesNotAccrueAgain()
    {
        var loan = JobTestSupport.ActiveLoan();
        var time = new FixedTimeProvider(loan.State.DisbursedAt!.Value.Date.AddDays(3));
        _repository.GetByIdAsync(loan.Id, Arg.Any<CancellationToken>()).Returns(loan);
        var job = CreateJob(JobTestSupport.CatalogReturning(ContractStreamTypes.LoanContract, loan.Id), time);

        await job.ExecuteAsync();
        await job.ExecuteAsync();

        await _repository.Received(1).SaveAsync(loan, Arg.Any<CancellationToken>());
        loan.UncommittedEvents.OfType<InterestAccrued>().Should().ContainSingle();
    }

    [Fact]
    public async Task ExecuteAsync_LoanNotActive_IsSkippedWithoutSaving()
    {
        var approved = LoanContractAggregate.Create(
            Guid.NewGuid(), new Money(10_000m, "USD"), new InterestRate(12m, RateType.Fixed, 0m, null),
            12, AmortizationMethod.French, new FrenchAmortizationCalculator(), new Dictionary<string, object>());
        approved.ClearUncommittedEvents();
        _repository.GetByIdAsync(approved.Id, Arg.Any<CancellationToken>()).Returns(approved);

        await CreateJob(
            JobTestSupport.CatalogReturning(ContractStreamTypes.LoanContract, approved.Id),
            new FixedTimeProvider(DateTime.UtcNow.AddDays(10))).ExecuteAsync();

        await _repository.DidNotReceive().SaveAsync(Arg.Any<LoanContractAggregate>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task ExecuteAsync_ErrorInOneLoan_DoesNotStopTheRun()
    {
        var failing = Guid.NewGuid();
        var good = JobTestSupport.ActiveLoan();
        _repository.GetByIdAsync(failing, Arg.Any<CancellationToken>())
            .Returns<LoanContractAggregate?>(_ => throw new InvalidOperationException("boom"));
        _repository.GetByIdAsync(good.Id, Arg.Any<CancellationToken>()).Returns(good);

        await CreateJob(
            JobTestSupport.CatalogReturning(ContractStreamTypes.LoanContract, failing, good.Id),
            new FixedTimeProvider(good.State.DisbursedAt!.Value.Date.AddDays(2))).ExecuteAsync();

        await _repository.Received(1).SaveAsync(good, Arg.Any<CancellationToken>());
    }
}

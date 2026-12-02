using CreditSystem.Application.Job;
using CreditSystem.Domain.Abstractions;
using CreditSystem.Domain.Abstractions.EventStore;
using CreditSystem.Domain.Abstractions.Repositories;
using CreditSystem.Domain.Aggregates.LoanContract;
using CreditSystem.Domain.Aggregates.LoanContract.Events;
using CreditSystem.Domain.Enums;
using CreditSystem.Domain.Models;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;

namespace CreditSystem.Tests.Application.Jobs;

/// <summary>Proceso diario de mora: vencimiento, cargos tras la gracia e idempotencia por fecha contable.</summary>
public class PaymentMissedJobTests
{
    private readonly ILoanContractRepository _repository = Substitute.For<ILoanContractRepository>();
    private readonly IUnderwritingPolicyRepository _policyRepo = Substitute.For<IUnderwritingPolicyRepository>();
    private readonly ICreditProductRepository _productRepo = Substitute.For<ICreditProductRepository>();

    private PaymentMissedJob CreateJob(UnderwritingPolicy policy, LoanContractAggregate loan, int daysPastDue)
    {
        _policyRepo.GetActiveAsync(Arg.Any<CancellationToken>()).Returns(policy);
        _repository.GetByIdAsync(loan.Id, Arg.Any<CancellationToken>()).Returns(loan);
        var time = new FixedTimeProvider(loan.State.NextPaymentDue!.Value.AddDays(daysPastDue));
        return new PaymentMissedJob(
            JobTestSupport.CatalogReturning(ContractStreamTypes.LoanContract, loan.Id),
            _repository,
            NullLogger<PaymentMissedJob>.Instance,
            _policyRepo,
            _productRepo,
            time);
    }

    private static UnderwritingPolicy Policy(decimal penaltyRate = 0m, decimal lateFee = 0m, int grace = 5) =>
        new(8m, 90, NoScoreBehavior.ApproveWithPenalty,
            GracePeriodDays: grace, PenaltyRate: penaltyRate, OriginationFeeRate: 0m, LateFeeAmount: lateFee);

    [Fact]
    public async Task ExecuteAsync_FirstDayAfterDue_RecordsPastDueWithoutCharges()
    {
        var loan = JobTestSupport.ActiveLoan();

        await CreateJob(Policy(36.5m, 25m), loan, daysPastDue: 3).ExecuteAsync();

        await _repository.Received(1).SaveAsync(loan, Arg.Any<CancellationToken>());
        loan.UncommittedEvents.OfType<PaymentMissed>().Should().ContainSingle();
        loan.UncommittedEvents.OfType<LateFeeCharged>().Should().BeEmpty("dentro de la gracia no hay cargos");
        loan.UncommittedEvents.OfType<PenaltyInterestAccrued>().Should().BeEmpty();
        loan.State.Status.Should().Be(ContractStatus.PastDue);
    }

    [Fact]
    public async Task ExecuteAsync_DueDateNotReached_DoesNothing()
    {
        var loan = JobTestSupport.ActiveLoan();

        await CreateJob(Policy(), loan, daysPastDue: 0).ExecuteAsync();

        await _repository.DidNotReceive().SaveAsync(Arg.Any<LoanContractAggregate>(), Arg.Any<CancellationToken>());
        loan.UncommittedEvents.Should().BeEmpty();
    }

    [Fact]
    public async Task ExecuteAsync_PastGrace_ChargesTheFixedFeeAndDailyPenaltyOnOverduePrincipal()
    {
        // 30 días de atraso, gracia = 5 => se cobran 25 días de interés moratorio sobre el capital vencido
        var loan = JobTestSupport.ActiveLoan(10_000m);

        await CreateJob(Policy(penaltyRate: 36.5m, lateFee: 25m), loan, daysPastDue: 30).ExecuteAsync();

        var inst = loan.State.Installments.First();
        loan.UncommittedEvents.OfType<LateFeeCharged>().Single().Amount.Amount.Should().Be(25m);
        var penalty = loan.UncommittedEvents.OfType<PenaltyInterestAccrued>().Single();
        penalty.PrincipalBase.Amount.Should().Be(inst.PrincipalDue);
        penalty.Amount.Amount.Should().BeApproximately(inst.PrincipalDue * (36.5m / 100m / 365m) * 25, 0.01m);
    }

    [Fact]
    public async Task ExecuteAsync_ProductWithoutCharges_OnlyMarksPastDue()
    {
        var loan = JobTestSupport.ActiveLoan();

        await CreateJob(Policy(penaltyRate: 0m, lateFee: 0m), loan, daysPastDue: 30).ExecuteAsync();

        loan.UncommittedEvents.OfType<PaymentMissed>().Should().ContainSingle();
        loan.UncommittedEvents.OfType<LateFeeCharged>().Should().BeEmpty();
        loan.UncommittedEvents.OfType<PenaltyInterestAccrued>().Should().BeEmpty();
    }

    [Fact]
    public async Task ExecuteAsync_NonUsdLoan_UsesTheLoanCurrencyForFeesAndPenalty()
    {
        var loan = JobTestSupport.ActiveLoan(currency: "CRC");

        await CreateJob(Policy(36.5m, 25m), loan, daysPastDue: 30).ExecuteAsync();

        loan.UncommittedEvents.OfType<LateFeeCharged>().Single().Amount.Currency.Should().Be("CRC");
        loan.UncommittedEvents.OfType<PenaltyInterestAccrued>().Single().Amount.Currency.Should().Be("CRC");
    }

    [Fact]
    public async Task ExecuteAsync_SameAccountingDateTwice_DoesNotRecordAgain()
    {
        var loan = JobTestSupport.ActiveLoan();
        var job = CreateJob(Policy(36.5m, 25m), loan, daysPastDue: 30);

        await job.ExecuteAsync();
        var eventsAfterFirstRun = loan.UncommittedEvents.Count;
        await job.ExecuteAsync();

        loan.UncommittedEvents.Count.Should().Be(eventsAfterFirstRun);
        await _repository.Received(1).SaveAsync(loan, Arg.Any<CancellationToken>());
    }
}

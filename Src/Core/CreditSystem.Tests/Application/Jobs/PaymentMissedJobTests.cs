using CreditSystem.Application.Configuration;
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
using Microsoft.Extensions.Options;
using NSubstitute;

namespace CreditSystem.Tests.Application.Jobs;

public class PaymentMissedJobTests
{
    private readonly ILoanContractRepository _repository = Substitute.For<ILoanContractRepository>();
    private readonly IUnderwritingPolicyRepository _policyRepo = Substitute.For<IUnderwritingPolicyRepository>();

    private readonly LateFeeConfiguration _lateFeeConfig = new()
    {
        PercentageOfPayment = 5m,
        FixedAmount = 25m,
        DailyAmount = 0m,
        MaximumFee = 100m
    };

    private PaymentMissedJob CreateJob(UnderwritingPolicy policy, LoanContractAggregate loan, int daysPastDue)
    {
        _policyRepo.GetActiveAsync(Arg.Any<CancellationToken>()).Returns(policy);
        _repository.GetByIdAsync(loan.Id, Arg.Any<CancellationToken>()).Returns(loan);
        var time = new FixedTimeProvider(loan.State.NextPaymentDue!.Value.AddDays(daysPastDue));
        return new PaymentMissedJob(
            JobTestSupport.CatalogReturning(ContractStreamTypes.LoanContract, loan.Id),
            _repository,
            Options.Create(_lateFeeConfig),
            NullLogger<PaymentMissedJob>.Instance,
            _policyRepo,
            time);
    }

    [Fact]
    public async Task ExecuteAsync_LoanWithinGracePeriod_ShouldSkipWithoutRecordingMissedPayment()
    {
        var policy = new UnderwritingPolicy(8m, 90, NoScoreBehavior.ApproveWithPenalty,
            GracePeriodDays: 5, PenaltyRate: 0m, OriginationFeeRate: 0m);
        var loan = JobTestSupport.ActiveLoan();

        await CreateJob(policy, loan, daysPastDue: 3).ExecuteAsync();

        await _repository.DidNotReceive().SaveAsync(Arg.Any<LoanContractAggregate>(), Arg.Any<CancellationToken>());
        loan.UncommittedEvents.Should().BeEmpty();
    }

    [Fact]
    public async Task ExecuteAsync_LoanPastGracePeriod_ShouldRecordMissedPaymentWithPenaltyInterest()
    {
        // 30 días de atraso, gracia = 5, tasa de mora = 36.5% anual
        var policy = new UnderwritingPolicy(8m, 90, NoScoreBehavior.ApproveWithPenalty,
            GracePeriodDays: 5, PenaltyRate: 36.5m, OriginationFeeRate: 0m);
        var principal = 10_000m;
        var loan = JobTestSupport.ActiveLoan(principal);
        var daysOverdue = 30;

        await CreateJob(policy, loan, daysOverdue).ExecuteAsync();

        await _repository.Received(1).SaveAsync(loan, Arg.Any<CancellationToken>());
        var missedEvent = loan.UncommittedEvents.OfType<PaymentMissed>().Single();

        // 10000 × (36.5/100/365) × 30 = 30
        var expectedPenalty = principal * (36.5m / 100m / 365m) * daysOverdue;
        missedEvent.PenaltyInterestAccrued.Amount.Should().BeApproximately(expectedPenalty, 0.01m);
    }

    [Fact]
    public async Task ExecuteAsync_ZeroPenaltyRate_ShouldRecordMissedPaymentWithZeroPenaltyInterest()
    {
        var policy = new UnderwritingPolicy(8m, 90, NoScoreBehavior.ApproveWithPenalty,
            GracePeriodDays: 5, PenaltyRate: 0m, OriginationFeeRate: 0m);
        var loan = JobTestSupport.ActiveLoan();

        await CreateJob(policy, loan, daysPastDue: 30).ExecuteAsync();

        loan.UncommittedEvents.OfType<PaymentMissed>().Single().PenaltyInterestAccrued.Amount.Should().Be(0m);
    }

    [Fact]
    public async Task ExecuteAsync_NonUsdLoan_UsesTheLoanCurrencyForFeesAndPenalty()
    {
        // Antes la moneda llegaba fija en 'USD' desde la consulta; ahora la determina el aggregate.
        var policy = new UnderwritingPolicy(8m, 90, NoScoreBehavior.ApproveWithPenalty,
            GracePeriodDays: 5, PenaltyRate: 36.5m, OriginationFeeRate: 0m);
        var loan = JobTestSupport.ActiveLoan(currency: "CRC");

        await CreateJob(policy, loan, daysPastDue: 30).ExecuteAsync();

        var missed = loan.UncommittedEvents.OfType<PaymentMissed>().Single();
        missed.LateFeeApplied.Currency.Should().Be("CRC");
        missed.PenaltyInterestAccrued.Currency.Should().Be("CRC");
    }

    [Fact]
    public async Task ExecuteAsync_MissedAlreadyRecorded_DoesNotRecordAgain()
    {
        var policy = new UnderwritingPolicy(8m, 90, NoScoreBehavior.ApproveWithPenalty,
            GracePeriodDays: 5, PenaltyRate: 0m, OriginationFeeRate: 0m);
        var loan = JobTestSupport.ActiveLoan();
        var job = CreateJob(policy, loan, daysPastDue: 30);

        await job.ExecuteAsync();
        await job.ExecuteAsync();

        loan.UncommittedEvents.OfType<PaymentMissed>().Should().ContainSingle();
        await _repository.Received(1).SaveAsync(loan, Arg.Any<CancellationToken>());
    }
}

using CreditSystem.Domain.Aggregates.LoanContract;
using CreditSystem.Domain.Aggregates.LoanContract.Events;
using CreditSystem.Domain.Enums;
using CreditSystem.Domain.Exceptions;
using CreditSystem.Domain.Services.Amortization;
using CreditSystem.Domain.ValueObjects;
using FluentAssertions;

namespace CreditSystem.Tests.Domain.Aggregates;

/// <summary>Recálculo del plan cuando un pago abona a capital más allá de lo exigible.</summary>
public class PrepaymentRecalculationTests
{
    private const string Cur = "CRC";
    private static readonly DateTime Day0 = new(2026, 3, 10, 0, 0, 0, DateTimeKind.Utc);

    private static LoanContractAggregate ActiveLoan(PrepaymentRecalculation? mode = null)
    {
        var loan = LoanContractAggregate.Create(
            Guid.NewGuid(), new Money(10_000m, Cur), new InterestRate(12m, RateType.Fixed, 0m, null), 12,
            AmortizationMethod.French, new FrenchAmortizationCalculator(), new Dictionary<string, object>(),
            businessDate: Day0, prepaymentRecalculation: mode);
        loan.Disburse("WIRE", "CR1");
        loan.ConfirmDisbursement("test");
        loan.WithBusinessDate(Day0.AddDays(10));
        loan.TryAccrueInterest(Day0.AddDays(10));
        return loan;
    }

    private static decimal Cuota(LoanContractAggregate loan) => loan.State.Installments.First().Scheduled;

    private static void Pay(LoanContractAggregate loan, decimal amount) =>
        loan.ApplyPayment(Guid.NewGuid(), new Money(amount, Cur), PaymentMethod.ACH);

    [Fact]
    public void DefaultMode_IsReduceTerm()
    {
        ActiveLoan().State.PrepaymentRecalculation.Should().Be(PrepaymentRecalculation.ReduceTerm);
    }

    [Fact]
    public void ReduceTerm_KeepsTheInstallmentAndDropsTheLastOnes()
    {
        var loan = ActiveLoan();
        var cuota = Cuota(loan);

        Pay(loan, cuota + 3_000m);

        var e = loan.UncommittedEvents.OfType<PaymentApplied>().Single();
        e.RecalculatedEntries.Should().NotBeNullOrEmpty();
        loan.State.Installments.Count.Should().BeLessThan(12);
        loan.State.TermMonths.Should().Be(loan.State.Installments.Count);
        loan.State.Schedule.Entries.Count.Should().Be(loan.State.Installments.Count);
        loan.State.Installments.Skip(1).Take(loan.State.Installments.Count - 2)
            .Should().OnlyContain(i => i.Scheduled == cuota, "la cuota se mantiene");
        loan.State.Installments.Last().Scheduled.Should().BeLessThanOrEqualTo(cuota);
        loan.State.Installments.Last().DueDate.Should().Be(loan.State.Schedule.Entries.Last().DueDate);
        loan.State.Schedule.Entries.Last().Balance.Amount.Should().Be(0m);
    }

    [Fact]
    public void ReduceInstallment_KeepsTheTermAndLowersTheInstallment()
    {
        var loan = ActiveLoan(PrepaymentRecalculation.ReduceInstallment);
        var cuota = Cuota(loan);

        Pay(loan, cuota + 3_000m);

        loan.State.Installments.Count.Should().Be(12, "el plazo se mantiene");
        loan.State.Installments.Skip(1).Should().OnlyContain(i => i.Scheduled < cuota);
        loan.State.Installments.First().Status.Should().Be(InstallmentStatus.Paid);
        loan.State.Installments.Skip(1).Select(i => i.DueDate)
            .Should().Equal(loan.State.Schedule.Entries.Skip(1).Select(x => x.DueDate));
    }

    [Fact]
    public void ReduceInstallment_FutureInstallmentsRetireTheRemainingBalance()
    {
        var loan = ActiveLoan(PrepaymentRecalculation.ReduceInstallment);
        Pay(loan, Cuota(loan) + 3_000m);

        var future = loan.State.Installments.Skip(1).ToList();
        var principalPlanned = loan.State.Schedule.Entries.Skip(1).Sum(x => x.Principal.Amount);

        principalPlanned.Should().BeApproximately(loan.State.CurrentBalance.Amount, 0.05m);
        future.Sum(i => i.Scheduled).Should().BeGreaterThan(loan.State.CurrentBalance.Amount);
    }

    [Fact]
    public void PaymentWithoutExcess_DoesNotRecalculateThePlan()
    {
        var loan = ActiveLoan();

        Pay(loan, Cuota(loan));

        loan.UncommittedEvents.OfType<PaymentApplied>().Single().RecalculatedEntries.Should().BeNull();
        loan.State.Installments.Count.Should().Be(12);
    }

    [Fact]
    public void ChangingTheMode_EmitsAnEvent_AndSameModeEmitsNothing()
    {
        var loan = ActiveLoan();
        loan.ClearUncommittedEvents();

        loan.ChangePrepaymentRecalculation(PrepaymentRecalculation.ReduceInstallment).Should().BeTrue();
        loan.State.PrepaymentRecalculation.Should().Be(PrepaymentRecalculation.ReduceInstallment);
        var e = loan.UncommittedEvents.OfType<PrepaymentRecalculationChanged>().Single();
        e.Previous.Should().Be(PrepaymentRecalculation.ReduceTerm);

        loan.ChangePrepaymentRecalculation(PrepaymentRecalculation.ReduceInstallment).Should().BeFalse();
        loan.UncommittedEvents.OfType<PrepaymentRecalculationChanged>().Should().ContainSingle();
    }

    [Fact]
    public void ChangingTheMode_OnALoanThatIsNotLive_IsRejected()
    {
        var loan = LoanContractAggregate.Create(
            Guid.NewGuid(), new Money(10_000m, Cur), new InterestRate(12m, RateType.Fixed, 0m, null), 12,
            AmortizationMethod.French, new FrenchAmortizationCalculator(), new Dictionary<string, object>());

        var act = () => loan.ChangePrepaymentRecalculation(PrepaymentRecalculation.ReduceInstallment);

        act.Should().Throw<DomainException>();
    }

    [Fact]
    public void Rehydration_RestoresTheRecalculatedPlan()
    {
        var loan = ActiveLoan(PrepaymentRecalculation.ReduceInstallment);
        Pay(loan, Cuota(loan) + 3_000m);

        var rebuilt = new LoanContractAggregate(null, loan.UncommittedEvents);

        rebuilt.State.Installments.Should().BeEquivalentTo(loan.State.Installments);
        rebuilt.State.Schedule.Entries.Should().BeEquivalentTo(loan.State.Schedule.Entries);
        rebuilt.State.TermMonths.Should().Be(loan.State.TermMonths);
        rebuilt.State.PrepaymentRecalculation.Should().Be(PrepaymentRecalculation.ReduceInstallment);
    }
}

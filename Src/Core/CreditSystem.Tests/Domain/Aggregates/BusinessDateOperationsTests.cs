using CreditSystem.Domain.Abstractions.Events;
using CreditSystem.Domain.Aggregates.LoanContract;
using CreditSystem.Domain.Aggregates.LoanContract.Events;
using CreditSystem.Domain.Enums;
using CreditSystem.Domain.Services.Amortization;
using CreditSystem.Domain.ValueObjects;
using CreditSystem.Tests.Application.Jobs;
using FluentAssertions;

namespace CreditSystem.Tests.Domain.Aggregates;

/// <summary>D-08: el aggregate opera con la fecha contable que se le fija, no con el reloj del sistema.</summary>
public class BusinessDateOperationsTests
{
    private static readonly DateTime Day0 = new(2026, 3, 10, 0, 0, 0, DateTimeKind.Utc);

    private static LoanContractAggregate ActiveLoanAt(DateTime businessDate)
    {
        var loan = LoanContractAggregate.Create(
            Guid.NewGuid(), new Money(10_000m, "CRC"), new InterestRate(12m, RateType.Fixed, 0m, null), 12,
            AmortizationMethod.French, new FrenchAmortizationCalculator(), new Dictionary<string, object>(),
            businessDate: businessDate);
        loan.Disburse("WIRE", "CR1");
        loan.ConfirmDisbursement("test");
        loan.ClearUncommittedEvents();
        return loan;
    }

    [Fact]
    public void Disbursement_IsDatedWithTheBusinessDate_NotTheSystemClock()
    {
        var loan = ActiveLoanAt(Day0);

        loan.State.DisbursedAt.Should().Be(Day0);
        loan.State.Schedule.Entries.First().DueDate.Date.Should().Be(Day0.AddMonths(1));
    }

    [Fact]
    public void NewEvents_CarryBusinessDate_AndKeepTechnicalOccurredAt()
    {
        var loan = ActiveLoanAt(Day0);
        loan.WithBusinessDate(Day0.AddDays(1));

        loan.TryAccrueInterest(loan.BusinessDate).Should().BeTrue();

        var e = loan.UncommittedEvents.OfType<InterestAccrued>().Single();
        e.BusinessDate.Should().Be(Day0.AddDays(1));
        e.OccurredAt.Date.Should().BeAfter(Day0);   // reloj real, no la fecha contable
    }

    [Fact]
    public void Accrual_SameBusinessDate_DoesNothing_NextDayAccruesOneDay()
    {
        var loan = ActiveLoanAt(Day0);

        loan.TryAccrueInterest(loan.BusinessDate).Should().BeFalse();
        loan.UncommittedEvents.Should().BeEmpty();

        loan.WithBusinessDate(Day0.AddDays(1));
        loan.TryAccrueInterest(loan.BusinessDate).Should().BeTrue();
        var e = loan.UncommittedEvents.OfType<InterestAccrued>().Single();
        e.PeriodStart.Date.Should().Be(Day0);
        e.PeriodEnd.Date.Should().Be(Day0.AddDays(1));
        e.Amount.Amount.Should().Be(new InterestRate(12m, RateType.Fixed, 0m, null).CalculateDailyInterest(new Money(10_000m, "CRC")).Amount);

        // Misma fecha contable otra vez: idempotente.
        loan.ClearUncommittedEvents();
        loan.TryAccrueInterest(loan.BusinessDate).Should().BeFalse();
    }

    [Fact]
    public void Accrual_AfterAJumpOf30Days_AccruesThirtyDays()
    {
        var loan = ActiveLoanAt(Day0);
        loan.WithBusinessDate(Day0.AddDays(30));

        loan.TryAccrueInterest(loan.BusinessDate).Should().BeTrue();

        var daily = new InterestRate(12m, RateType.Fixed, 0m, null).CalculateDailyInterest(new Money(10_000m, "CRC")).Amount;
        loan.UncommittedEvents.OfType<InterestAccrued>().Single().Amount.Amount.Should().Be(daily * 30);
    }

    [Fact]
    public void Payment_CarriesNextInstallment_FromTheSchedule()
    {
        var loan = ActiveLoanAt(Day0);
        var second = loan.State.Schedule.Entries.First(x => x.PaymentNumber == 2);

        loan.ApplyPayment(Guid.NewGuid(), new Money(1_000m, "CRC"), PaymentMethod.ACH);

        var e = loan.UncommittedEvents.OfType<PaymentApplied>().Single();
        e.NextPaymentDueDate.Should().Be(second.DueDate);
        e.NextPaymentAmount.Should().Be(second.TotalPayment.Amount);
        loan.State.NextPaymentDue.Should().Be(second.DueDate);
    }

    [Fact]
    public void Payment_UsesBusinessDate_ForLastPaymentDate()
    {
        var loan = ActiveLoanAt(Day0);
        loan.WithBusinessDate(Day0.AddDays(15));

        loan.ApplyPayment(Guid.NewGuid(), new Money(1_000m, "CRC"), PaymentMethod.ACH);

        loan.State.LastPaymentDate.Should().Be(Day0.AddDays(15));
    }

    [Fact]
    public void OverdueInstallment_IsDetectedWhenBusinessDatePassesTheDueDate()
    {
        var loan = ActiveLoanAt(Day0);
        var due = loan.State.NextPaymentDue!.Value;

        loan.GetOverdueInstallment(due.Date).Should().BeNull();            // el día del vencimiento aún no está vencida
        var overdue = loan.GetOverdueInstallment(due.Date.AddDays(10));
        overdue.Should().NotBeNull();
        overdue!.DaysOverdue.Should().Be(10);
    }

    [Fact]
    public void MissedPayment_IsRecordedOncePerBusinessDate_AndDaysOverdueFollowTheBusinessDate()
    {
        var loan = ActiveLoanAt(Day0);
        var due = loan.State.NextPaymentDue!.Value;
        loan.WithBusinessDate(due.Date.AddDays(10));

        var overdue = loan.GetOverdueInstallment(loan.BusinessDate)!;
        loan.RecordMissedPayment(overdue.PaymentNumber, overdue.DueDate, Money.Zero("CRC"));

        loan.UncommittedEvents.OfType<PaymentMissed>().Single().DaysOverdue.Should().Be(10);
        loan.GetOverdueInstallment(loan.BusinessDate).Should().BeNull("la cuota ya quedó registrada como incumplida");
        loan.State.Status.Should().Be(ContractStatus.PastDue);
    }

    [Fact]
    public void Rehydration_OfHistoricalEventsWithoutBusinessDate_FallsBackToOccurredAt()
    {
        var loan = LoanContractAggregate.Create(
            Guid.NewGuid(), new Money(10_000m, "CRC"), new InterestRate(12m, RateType.Fixed, 0m, null), 12,
            AmortizationMethod.French, new FrenchAmortizationCalculator(), new Dictionary<string, object>(),
            businessDate: Day0);
        loan.Disburse("WIRE", "CR1");
        loan.ConfirmDisbursement("test");
        loan.ApplyPayment(Guid.NewGuid(), new Money(500m, "CRC"), PaymentMethod.ACH);

        // Eventos como los de antes de business-date: sin BusinessDate.
        var historical = loan.UncommittedEvents
            .Select(e => (IDomainEvent)((DomainEvent)e with { BusinessDate = null }))
            // Un pago anterior a installment-level-delinquency tampoco traía el reparto por cuota.
            .Select(e => e is PaymentApplied p ? p with { Allocations = null } : e)
            .ToList();
        var payment = historical.OfType<PaymentApplied>().Single();

        var rebuilt = new LoanContractAggregate(null, historical);

        rebuilt.State.LastPaymentDate.Should().Be(payment.OccurredAt);
        rebuilt.State.PaymentsMade.Should().Be(1);
    }

    [Fact]
    public void Rehydration_OfEventsWithBusinessDate_UsesIt_NotOccurredAt()
    {
        var loan = LoanContractAggregate.Create(
            Guid.NewGuid(), new Money(10_000m, "CRC"), new InterestRate(12m, RateType.Fixed, 0m, null), 12,
            AmortizationMethod.French, new FrenchAmortizationCalculator(), new Dictionary<string, object>(),
            businessDate: Day0);
        loan.Disburse("WIRE", "CR1");
        loan.ConfirmDisbursement("test");
        loan.WithBusinessDate(Day0.AddDays(15));
        loan.ApplyPayment(Guid.NewGuid(), new Money(500m, "CRC"), PaymentMethod.ACH);

        var rebuilt = new LoanContractAggregate(null, loan.UncommittedEvents);

        rebuilt.State.LastPaymentDate.Should().Be(Day0.AddDays(15));
    }
}

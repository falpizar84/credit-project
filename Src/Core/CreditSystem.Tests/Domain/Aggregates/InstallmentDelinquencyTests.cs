using CreditSystem.Domain.Abstractions.Events;
using CreditSystem.Domain.Aggregates.LoanContract;
using CreditSystem.Domain.Aggregates.LoanContract.Events;
using CreditSystem.Domain.Enums;
using CreditSystem.Domain.Services.Amortization;
using CreditSystem.Domain.ValueObjects;
using FluentAssertions;

namespace CreditSystem.Tests.Domain.Aggregates;

/// <summary>Estado por cuota, mora vigente, cargos tras la gracia y salida de mora (installment-level-delinquency).</summary>
public class InstallmentDelinquencyTests
{
    private const string Cur = "CRC";
    private static readonly DateTime Day0 = new(2026, 3, 10, 0, 0, 0, DateTimeKind.Utc);

    private static LoanContractAggregate ActiveLoan()
    {
        var loan = LoanContractAggregate.Create(
            Guid.NewGuid(), new Money(10_000m, Cur), new InterestRate(12m, RateType.Fixed, 0m, null), 12,
            AmortizationMethod.French, new FrenchAmortizationCalculator(), new Dictionary<string, object>(),
            businessDate: Day0);
        loan.Disburse("WIRE", "CR1");
        loan.ConfirmDisbursement("test");
        return loan;
    }

    /// <summary>Avanza la fecha contable y devenga interés a esa fecha (lo que hace el cierre).</summary>
    private static void Advance(LoanContractAggregate loan, DateTime date)
    {
        loan.WithBusinessDate(date);
        loan.TryAccrueInterest(date);
    }

    private static DateTime Due(LoanContractAggregate loan, int number) =>
        loan.State.Installments.Single(i => i.Number == number).DueDate;

    private static InstallmentState Inst(LoanContractAggregate loan, int number) =>
        loan.State.Installments.Single(i => i.Number == number);

    private static void Pay(LoanContractAggregate loan, decimal amount) =>
        loan.ApplyPayment(Guid.NewGuid(), new Money(amount, Cur), PaymentMethod.ACH);

    private static IEnumerable<T> Events<T>(LoanContractAggregate loan) where T : IDomainEvent =>
        loan.UncommittedEvents.OfType<T>();

    // ---- Pago parcial antes del vencimiento -------------------------------------------------------------------

    [Fact]
    public void TwoPartialPaymentsBeforeDue_CoverTheInstallment()
    {
        var loan = ActiveLoan();
        var cuota = Inst(loan, 1).Scheduled;
        Advance(loan, Day0.AddDays(10));

        var half = Math.Round(cuota / 2, 2);
        Pay(loan, half);
        Inst(loan, 1).Status.Should().Be(InstallmentStatus.Partial);
        loan.State.PaymentsMade.Should().Be(0);
        loan.State.NextPaymentDue.Should().Be(Due(loan, 1));
        loan.State.Status.Should().Be(ContractStatus.Active);

        Pay(loan, cuota - half);
        Inst(loan, 1).Status.Should().Be(InstallmentStatus.Paid);
        loan.State.PaymentsMade.Should().Be(1);
        loan.State.NextPaymentDue.Should().Be(Due(loan, 2));
    }

    [Fact]
    public void PaymentLargerThanTheCurrentInstallment_SendsTheExcessToPrincipal()
    {
        var loan = ActiveLoan();
        var cuota = Inst(loan, 1).Scheduled;
        Advance(loan, Day0.AddDays(10));
        var balanceBefore = loan.State.CurrentBalance.Amount;

        Pay(loan, cuota + 500m);

        var e = Events<PaymentApplied>(loan).Single();
        e.ExcessToPrincipal.Should().Be(500m);
        Inst(loan, 1).Status.Should().Be(InstallmentStatus.Paid);
        Inst(loan, 2).Status.Should().Be(InstallmentStatus.Pending, "el excedente no adelanta cuotas en esta fase");
        (balanceBefore - loan.State.CurrentBalance.Amount).Should().Be(e.PrincipalPaid.Amount);
        e.PrincipalPaid.Amount.Should().BeGreaterThan(500m);
    }

    // ---- Vencimiento ------------------------------------------------------------------------------------------

    [Fact]
    public void UnpaidInstallment_BecomesPastDueTheDayAfter_WithoutCharges_AndIsIdempotent()
    {
        var loan = ActiveLoan();
        var due = Due(loan, 1);
        Advance(loan, due);
        loan.ProcessDelinquency(due, 5, 36m, 150m, 90).Should().BeFalse("el día del vencimiento aún no está vencida");

        Advance(loan, due.AddDays(1));
        loan.ProcessDelinquency(due.AddDays(1), 5, 36m, 150m, 90).Should().BeTrue();

        loan.State.Status.Should().Be(ContractStatus.PastDue);
        Inst(loan, 1).Status.Should().Be(InstallmentStatus.PastDue);
        Events<PaymentMissed>(loan).Single().LateFeeApplied.Amount.Should().Be(0m);
        Events<LateFeeCharged>(loan).Should().BeEmpty();

        loan.ProcessDelinquency(due.AddDays(1), 5, 36m, 150m, 90).Should().BeFalse("misma fecha contable");
    }

    [Fact]
    public void PartiallyPaidInstallment_BecomesPastDueWithTheMissingAmount()
    {
        var loan = ActiveLoan();
        var cuota = Inst(loan, 1).Scheduled;
        var due = Due(loan, 1);
        Advance(loan, Day0.AddDays(10));
        Pay(loan, cuota * 0.6m);

        Advance(loan, due.AddDays(1));
        loan.ProcessDelinquency(due.AddDays(1), 5, 0m, 0m, 90);

        loan.State.Status.Should().Be(ContractStatus.PastDue);
        Inst(loan, 1).RegularPending.Should().BeApproximately(cuota * 0.4m, 0.02m);
    }

    // ---- Cargos tras la gracia --------------------------------------------------------------------------------

    [Fact]
    public void Charges_StartAfterGrace_DailyPenaltyOnOverduePrincipal_FeeOnlyOncePerInstallment()
    {
        var loan = ActiveLoan();
        var due = Due(loan, 1);
        Advance(loan, due.AddDays(1));
        loan.ProcessDelinquency(due.AddDays(1), 5, 36m, 150m, 90);

        Advance(loan, due.AddDays(3));
        loan.ProcessDelinquency(due.AddDays(3), 5, 36m, 150m, 90).Should().BeFalse("dentro de la gracia no hay cargos");

        Advance(loan, due.AddDays(7));
        loan.ProcessDelinquency(due.AddDays(7), 5, 36m, 150m, 90).Should().BeTrue();
        var principalBase = Inst(loan, 1).PrincipalPending;
        Events<LateFeeCharged>(loan).Single().Amount.Amount.Should().Be(150m);
        var first = Events<PenaltyInterestAccrued>(loan).Single();
        first.PeriodStart.Date.Should().Be(due.AddDays(5), "los 5 días de gracia no se cobran");
        first.Amount.Amount.Should().Be(Math.Round(principalBase * 0.36m / 365m * 2, 2), "días 6 y 7");

        Advance(loan, due.AddDays(8));
        loan.ProcessDelinquency(due.AddDays(8), 5, 36m, 150m, 90);
        Events<LateFeeCharged>(loan).Should().HaveCount(1, "el cargo es uno por cuota");
        Events<PenaltyInterestAccrued>(loan).Should().HaveCount(2);
        Events<PenaltyInterestAccrued>(loan).Last().Amount.Amount
            .Should().Be(Math.Round(principalBase * 0.36m / 365m, 2), "un día más");

        loan.ProcessDelinquency(due.AddDays(8), 5, 36m, 150m, 90).Should().BeFalse("misma fecha contable");
        Inst(loan, 1).LateFeePending.Should().Be(150m);
    }

    [Fact]
    public void ProductWithoutCharges_StaysPastDueWithoutAddingCharges()
    {
        var loan = ActiveLoan();
        var due = Due(loan, 1);
        Advance(loan, due.AddDays(20));

        loan.ProcessDelinquency(due.AddDays(20), 5, 0m, 0m, 90);

        loan.State.Status.Should().Be(ContractStatus.PastDue);
        Events<LateFeeCharged>(loan).Should().BeEmpty();
        Events<PenaltyInterestAccrued>(loan).Should().BeEmpty();
        loan.State.AccruedPenaltyInterest.Amount.Should().Be(0m);
    }

    [Fact]
    public void RegularInterest_KeepsAccruingWhilePastDue()
    {
        var loan = ActiveLoan();
        var due = Due(loan, 1);
        Advance(loan, due.AddDays(1));
        loan.ProcessDelinquency(due.AddDays(1), 5, 0m, 0m, 90);
        loan.ClearUncommittedEvents();

        loan.WithBusinessDate(due.AddDays(2));
        loan.TryAccrueInterest(due.AddDays(2)).Should().BeTrue();
    }

    // ---- Prelación y salida de mora ---------------------------------------------------------------------------

    private static LoanContractAggregate PastDueWithCharges(out DateTime asOf)
    {
        var loan = ActiveLoan();
        var due = Due(loan, 1);
        asOf = due.AddDays(7);
        Advance(loan, due.AddDays(1));
        loan.ProcessDelinquency(due.AddDays(1), 5, 36m, 150m, 90);
        Advance(loan, asOf);
        loan.ProcessDelinquency(asOf, 5, 36m, 150m, 90);
        loan.ClearUncommittedEvents();
        return loan;
    }

    [Fact]
    public void PaymentInArrears_CoversChargesBeforeTheInstallment()
    {
        var loan = PastDueWithCharges(out _);
        var inst = Inst(loan, 1);
        var charges = inst.ChargesPending;
        var regularBefore = inst.RegularPending;

        Pay(loan, charges);

        Inst(loan, 1).ChargesPending.Should().Be(0m);
        Inst(loan, 1).RegularPending.Should().Be(regularBefore);
        loan.State.Status.Should().Be(ContractStatus.PastDue);
    }

    [Fact]
    public void PartialPaymentInArrears_DoesNotLeavePastDue()
    {
        var loan = PastDueWithCharges(out _);
        var total = Inst(loan, 1).TotalPending;

        Pay(loan, total / 2);

        loan.State.Status.Should().Be(ContractStatus.PastDue);
        Inst(loan, 1).Status.Should().Be(InstallmentStatus.PastDue);
    }

    [Fact]
    public void PayingEverythingOwed_ReturnsToActive_AndKeepsTheHistory()
    {
        var loan = PastDueWithCharges(out var asOf);
        var total = Inst(loan, 1).TotalPending;

        Pay(loan, total);

        loan.State.Status.Should().Be(ContractStatus.Active);
        Inst(loan, 1).Status.Should().Be(InstallmentStatus.Paid);
        loan.State.PaymentsMade.Should().Be(1);
        loan.State.PaymentsMissed.Should().Be(1, "historial");
        loan.State.MaxDaysPastDue.Should().BeGreaterThanOrEqualTo(7);
        loan.State.LastCuredAt.Should().Be(asOf.Date);
        loan.State.LastPastDueAt.Should().NotBeNull();
        loan.State.NextPaymentDue.Should().Be(Due(loan, 2));
    }

    [Fact]
    public void WithSeveralPastDueInstallments_PaymentCoversTheOldestFirst()
    {
        var loan = ActiveLoan();
        var asOf = Due(loan, 2).AddDays(1);
        Advance(loan, asOf);
        loan.ProcessDelinquency(asOf, 5, 0m, 0m, 90);
        loan.State.Installments.Count(i => i.IsPastDue).Should().Be(2);

        Pay(loan, Inst(loan, 1).TotalPending);

        Inst(loan, 1).Status.Should().Be(InstallmentStatus.Paid);
        Inst(loan, 2).Status.Should().Be(InstallmentStatus.PastDue);
        loan.State.Status.Should().Be(ContractStatus.PastDue);
    }

    [Fact]
    public void AfterCuring_ALaterMissedInstallment_PutsTheLoanBackInArrears()
    {
        var loan = ActiveLoan();
        var d1 = Due(loan, 1).AddDays(1);
        Advance(loan, d1);
        loan.ProcessDelinquency(d1, 5, 0m, 0m, 90);
        Pay(loan, Inst(loan, 1).TotalPending);
        loan.State.Status.Should().Be(ContractStatus.Active);

        var d2 = Due(loan, 2).AddDays(1);
        Advance(loan, d2);
        loan.ProcessDelinquency(d2, 5, 0m, 0m, 90).Should().BeTrue();

        loan.State.Status.Should().Be(ContractStatus.PastDue);
        Inst(loan, 2).Status.Should().Be(InstallmentStatus.PastDue);
        loan.State.PaymentsMissed.Should().Be(2);
    }

    // ---- Antigüedad y default ---------------------------------------------------------------------------------

    [Fact]
    public void DaysPastDue_FollowTheOldestUnpaidInstallment_EvenWithPartialPayments()
    {
        var loan = ActiveLoan();
        var due = Due(loan, 1);
        Advance(loan, due.AddDays(20));
        loan.ProcessDelinquency(due.AddDays(20), 5, 0m, 0m, 90);

        Pay(loan, Inst(loan, 1).TotalPending / 2);

        loan.DaysPastDue(due.AddDays(20)).Should().Be(20);
        loan.DaysPastDue(due).Should().Be(0);
    }

    [Fact]
    public void Default_IsTriggeredByTheDailyAgeAtTheThreshold()
    {
        var loan = ActiveLoan();
        var due = Due(loan, 1);
        Advance(loan, due.AddDays(1));
        loan.ProcessDelinquency(due.AddDays(1), 5, 0m, 0m, 90);

        Advance(loan, due.AddDays(89));
        loan.ProcessDelinquency(due.AddDays(89), 5, 0m, 0m, 90);
        loan.State.Status.Should().Be(ContractStatus.PastDue);

        Advance(loan, due.AddDays(90));
        loan.ProcessDelinquency(due.AddDays(90), 5, 0m, 0m, 90).Should().BeTrue();
        loan.State.Status.Should().Be(ContractStatus.Default);
    }

    // ---- Rehidratación ----------------------------------------------------------------------------------------

    [Fact]
    public void Rehydration_RestoresTheStateOfEveryInstallment()
    {
        var loan = ActiveLoan();
        var due = Due(loan, 1);
        Advance(loan, due.AddDays(1));
        loan.ProcessDelinquency(due.AddDays(1), 5, 36m, 150m, 90);
        Advance(loan, due.AddDays(7));
        loan.ProcessDelinquency(due.AddDays(7), 5, 36m, 150m, 90);
        Pay(loan, Inst(loan, 1).ChargesPending);

        var rebuilt = new LoanContractAggregate(null, loan.UncommittedEvents);

        rebuilt.State.Installments.Should().BeEquivalentTo(loan.State.Installments);
        rebuilt.State.Status.Should().Be(loan.State.Status);
        rebuilt.State.AccruedPenaltyInterest.Should().Be(loan.State.AccruedPenaltyInterest);
        rebuilt.State.TotalFees.Should().Be(loan.State.TotalFees);
    }

    [Fact]
    public void LegacyEvents_PaymentMissedWithFee_ThenLegacyPaymentOfThatInstallment_EndsActive()
    {
        var created = ActiveLoan();
        var first = created.State.Schedule.Entries.First();
        var history = new List<IDomainEvent>(created.UncommittedEvents);

        history.Add(new InterestAccrued
        {
            AggregateId = created.Id, Amount = first.Interest, PeriodStart = Day0, PeriodEnd = first.DueDate,
            PrincipalBalance = created.State.CurrentBalance, RateApplied = created.State.InterestRate
        });

        // Mora como se registraba antes: cargos de una vez, sin InterestDue/PrincipalDue.
        history.Add(new PaymentMissed
        {
            AggregateId = created.Id, PaymentNumber = 1, DueDate = first.DueDate, AmountDue = first.TotalPayment,
            DaysOverdue = 10, LateFeeApplied = new Money(50m, Cur), PenaltyInterestAccrued = new Money(5m, Cur)
        });
        // Pago de la cuota 1 anterior al reparto por cuota (Allocations nulo).
        history.Add(new PaymentApplied
        {
            AggregateId = created.Id, PaymentId = Guid.NewGuid(), TotalAmount = first.TotalPayment,
            PrincipalPaid = first.Principal, InterestPaid = first.Interest, PenaltyInterestPaid = new Money(5m, Cur),
            FeePaid = new Money(50m, Cur), NewBalance = created.State.CurrentBalance - first.Principal,
            PaymentNumber = 1, Method = PaymentMethod.ACH, SocialCapitalContributed = Money.Zero(Cur)
        });

        var rebuilt = new LoanContractAggregate(null, history);

        rebuilt.State.Status.Should().Be(ContractStatus.Active, "la mora pagada ya no deja al préstamo en mora");
        rebuilt.State.PaymentsMissed.Should().Be(1);
        rebuilt.State.Installments.Single(i => i.Number == 1).Status.Should().Be(InstallmentStatus.Paid);
    }
}

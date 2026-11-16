using CreditSystem.Domain.Aggregates.LoanContract;
using CreditSystem.Domain.Aggregates.LoanContract.Events;
using CreditSystem.Domain.Aggregates.RevolvingCredit;
using CreditSystem.Domain.Aggregates.RevolvingCredit.Events;
using CreditSystem.Domain.Enums;
using CreditSystem.Domain.Services.Amortization;
using CreditSystem.Domain.ValueObjects;
using FluentAssertions;

namespace CreditSystem.Tests.Domain.Aggregates;

/// <summary>
/// Operaciones batch (D-00): el aggregate decide si la operación le aplica; si no, la ignora sin eventos ni excepción.
/// </summary>
public class BatchOperationTests
{
    private readonly FrenchAmortizationCalculator _calculator = new();

    #region Loan helpers

    private LoanContractAggregate CreateApprovedLoan(RateType rateType = RateType.Fixed)
    {
        var rate = rateType == RateType.Variable
            ? new InterestRate(12.25m, RateType.Variable, 8.0m, "TBP_CRC")
            : new InterestRate(12m, RateType.Fixed, 0m, null);

        var aggregate = LoanContractAggregate.Create(
            customerId: Guid.NewGuid(),
            principal: new Money(10_000m, "USD"),
            rate: rate,
            termMonths: 12,
            amortizationMethod: AmortizationMethod.French,
            calculator: _calculator,
            evaluationMetadata: new Dictionary<string, object>());
        aggregate.ClearUncommittedEvents();
        return aggregate;
    }

    private LoanContractAggregate CreateActiveLoan(RateType rateType = RateType.Fixed)
    {
        var aggregate = CreateApprovedLoan(rateType);
        aggregate.Disburse("Transfer", "CR12345");
        aggregate.ConfirmDisbursement("test");
        aggregate.ClearUncommittedEvents();
        return aggregate;
    }

    #endregion

    #region Loan: TryAccrueInterest

    [Fact]
    public void Loan_TryAccrueInterest_WhenActive_EmitsInterestAccrued()
    {
        var loan = CreateActiveLoan();
        var asOf = loan.State.DisbursedAt!.Value.Date.AddDays(3);

        var applied = loan.TryAccrueInterest(asOf);

        applied.Should().BeTrue();
        var e = loan.UncommittedEvents.OfType<InterestAccrued>().Single();
        e.PeriodStart.Should().Be(loan.State.DisbursedAt!.Value.Date);
        e.PeriodEnd.Should().Be(asOf);
    }

    [Fact]
    public void Loan_TryAccrueInterest_NonUsdLoan_AccruesInLoanCurrency()
    {
        // Regresión: el interés se creaba en USD por defecto y fallaba con "Currency mismatch" en cualquier otra moneda.
        var loan = CreditSystem.Domain.Aggregates.LoanContract.LoanContractAggregate.Create(
            Guid.NewGuid(), new Money(1_000_000m, "CRC"), new InterestRate(12m, RateType.Fixed, 0m, null), 12,
            AmortizationMethod.French, new FrenchAmortizationCalculator(), new Dictionary<string, object>());
        loan.Disburse("Transfer", "CR1");
        loan.ConfirmDisbursement("test");
        var asOf = loan.State.DisbursedAt!.Value.Date.AddDays(3);

        loan.TryAccrueInterest(asOf).Should().BeTrue();

        loan.State.AccruedInterest.Currency.Should().Be("CRC");
        loan.State.AccruedInterest.Amount.Should().BeGreaterThan(0);
    }

    [Fact]
    public void Loan_TryAccrueInterest_SameDateTwice_IsIdempotent()
    {
        var loan = CreateActiveLoan();
        var asOf = loan.State.DisbursedAt!.Value.Date.AddDays(3);
        loan.TryAccrueInterest(asOf);
        loan.ClearUncommittedEvents();

        var applied = loan.TryAccrueInterest(asOf);

        applied.Should().BeFalse();
        loan.UncommittedEvents.Should().BeEmpty();
    }

    [Fact]
    public void Loan_TryAccrueInterest_WhenNotActive_IsIgnored()
    {
        var loan = CreateApprovedLoan();

        var applied = loan.TryAccrueInterest(DateTime.UtcNow.Date.AddDays(5));

        applied.Should().BeFalse();
        loan.UncommittedEvents.Should().BeEmpty();
    }

    #endregion

    #region Loan: GetOverdueInstallment

    [Fact]
    public void Loan_GetOverdueInstallment_WhenPastDue_ReturnsFirstInstallmentFromOwnState()
    {
        var loan = CreateActiveLoan();
        var due = loan.State.NextPaymentDue!.Value;

        var overdue = loan.GetOverdueInstallment(due.AddDays(10));

        overdue.Should().NotBeNull();
        overdue!.PaymentNumber.Should().Be(1);
        overdue.DueDate.Should().Be(due);
        overdue.DaysOverdue.Should().Be(10);
        overdue.AmountDue.Currency.Should().Be("USD");
        overdue.AmountDue.Should().Be(loan.State.Schedule.Entries.First().TotalPayment);
    }

    [Fact]
    public void Loan_GetOverdueInstallment_WhenNotYetDue_ReturnsNull()
    {
        var loan = CreateActiveLoan();

        loan.GetOverdueInstallment(loan.State.NextPaymentDue!.Value.AddDays(-1)).Should().BeNull();
    }

    [Fact]
    public void Loan_GetOverdueInstallment_WhenNotActiveOrDelinquent_ReturnsNull()
    {
        var loan = CreateApprovedLoan();

        loan.GetOverdueInstallment(DateTime.UtcNow.AddYears(1)).Should().BeNull();
    }

    [Fact]
    public void Loan_GetOverdueInstallment_WhenMissedAlreadyRecorded_ReturnsNull()
    {
        var loan = CreateActiveLoan();
        var asOf = loan.State.NextPaymentDue!.Value.AddDays(10);
        var overdue = loan.GetOverdueInstallment(asOf)!;
        loan.RecordMissedPayment(overdue.PaymentNumber, overdue.DueDate, Money.Zero("USD"), autoDefaultThresholdDays: 9999);

        loan.GetOverdueInstallment(asOf).Should().BeNull();
    }

    #endregion

    #region Loan: TryAdjustRate

    [Fact]
    public void Loan_TryAdjustRate_WhenFixedRate_IsIgnoredWithoutException()
    {
        var loan = CreateActiveLoan(RateType.Fixed);

        loan.AdjustableReferenceRateId.Should().BeNull();
        loan.TryAdjustRate(5.0m, DateTime.UtcNow).Should().BeFalse();
        loan.UncommittedEvents.Should().BeEmpty();
    }

    [Fact]
    public void Loan_TryAdjustRate_WhenVariableAndRateChanges_EmitsRateAdjusted()
    {
        var loan = CreateActiveLoan(RateType.Variable);

        loan.AdjustableReferenceRateId.Should().Be("TBP_CRC");
        loan.TryAdjustRate(5.0m, DateTime.UtcNow).Should().BeTrue();
        loan.UncommittedEvents.OfType<RateAdjusted>().Should().ContainSingle();
    }

    [Fact]
    public void Loan_TryAdjustRate_WhenRateUnchanged_ReturnsFalse()
    {
        var loan = CreateActiveLoan(RateType.Variable);

        loan.TryAdjustRate(4.25m, DateTime.UtcNow).Should().BeFalse();
        loan.UncommittedEvents.Should().BeEmpty();
    }

    #endregion

    #region Revolving helpers

    private static RevolvingCreditAggregate CreateActiveCreditLine(decimal draw = 1000m)
    {
        var line = RevolvingCreditAggregate.Create(
            customerId: Guid.NewGuid(),
            creditLimit: new Money(10_000m, "USD"),
            rate: new InterestRate(24m),
            minimumPaymentPercentage: 5m,
            minimumPaymentAmount: new Money(25m, "USD"),
            billingCycleDay: 15,
            gracePeriodDays: 21);
        line.Activate();
        if (draw > 0)
            line.DrawFunds(new Money(draw, "USD"), "test");
        line.ClearUncommittedEvents();
        return line;
    }

    #endregion

    #region Revolving: TryAccrueInterest

    [Fact]
    public void Revolving_TryAccrueInterest_WithBalance_EmitsAccrual()
    {
        var line = CreateActiveCreditLine();
        var asOf = line.State.ActivatedAt!.Value.Date.AddDays(2);

        line.TryAccrueInterest(asOf).Should().BeTrue();
        line.UncommittedEvents.OfType<RevolvingInterestAccrued>().Should().ContainSingle();
    }

    [Fact]
    public void Revolving_TryAccrueInterest_SameDateTwice_IsIdempotent()
    {
        var line = CreateActiveCreditLine();
        var asOf = line.State.ActivatedAt!.Value.Date.AddDays(2);
        line.TryAccrueInterest(asOf);
        line.ClearUncommittedEvents();

        line.TryAccrueInterest(asOf).Should().BeFalse();
        line.UncommittedEvents.Should().BeEmpty();
    }

    [Fact]
    public void Revolving_TryAccrueInterest_WithZeroBalance_IsIgnored()
    {
        var line = CreateActiveCreditLine(draw: 0m);

        line.TryAccrueInterest(DateTime.UtcNow.Date.AddDays(5)).Should().BeFalse();
        line.UncommittedEvents.Should().BeEmpty();
    }

    [Fact]
    public void Revolving_TryAccrueInterest_WhenPending_IsIgnored()
    {
        var line = RevolvingCreditAggregate.Create(
            Guid.NewGuid(), new Money(10_000m, "USD"), new InterestRate(24m),
            5m, new Money(25m, "USD"), 15, 21);
        line.ClearUncommittedEvents();

        line.TryAccrueInterest(DateTime.UtcNow.Date.AddDays(5)).Should().BeFalse();
    }

    #endregion

    #region Revolving: TryGenerateStatement

    [Fact]
    public void Revolving_TryGenerateStatement_BeforeNextStatementDate_IsIgnored()
    {
        var line = CreateActiveCreditLine();
        var next = line.State.NextStatementDate!.Value;

        line.TryGenerateStatement(next.AddDays(-1)).Should().BeFalse();
        line.UncommittedEvents.Should().BeEmpty();
    }

    [Fact]
    public void Revolving_TryGenerateStatement_OnNextStatementDate_EmitsStatementWithThatDate()
    {
        var line = CreateActiveCreditLine();
        var next = line.State.NextStatementDate!.Value.Date;

        line.TryGenerateStatement(next).Should().BeTrue();
        line.UncommittedEvents.OfType<StatementGenerated>().Single().StatementDate.Should().Be(next);
    }

    [Fact]
    public void Revolving_TryGenerateStatement_RepeatedSameDate_IsIdempotent()
    {
        var line = CreateActiveCreditLine();
        var next = line.State.NextStatementDate!.Value.Date;
        line.TryGenerateStatement(next);
        line.ClearUncommittedEvents();

        line.TryGenerateStatement(next).Should().BeFalse();
        line.UncommittedEvents.Should().BeEmpty();
    }

    #endregion
}

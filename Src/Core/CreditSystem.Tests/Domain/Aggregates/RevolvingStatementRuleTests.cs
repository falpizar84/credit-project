using CreditSystem.Domain.Aggregates.RevolvingCredit;
using CreditSystem.Domain.Aggregates.RevolvingCredit.Events;
using CreditSystem.Domain.Enums;
using CreditSystem.Domain.ValueObjects;
using FluentAssertions;

namespace CreditSystem.Tests.Domain.Aggregates;

/// <summary>Regla acordada: un pago >= mínimo con fecha de negocio <= vencimiento cumple el estado de cuenta.</summary>
public class RevolvingStatementRuleTests
{
    private static readonly DateTime CutOff = new(2026, 3, 15);

    // Saldo 1000 => mínimo = max(5% = 50, 25) = 50; vencimiento = corte + 21 días.
    private static RevolvingCreditAggregate LineWithStatement(decimal draw = 1000m)
    {
        var line = RevolvingCreditAggregate.Create(
            Guid.NewGuid(), new Money(10_000m, "USD"), new InterestRate(24m),
            5m, new Money(25m, "USD"), 15, 21);
        line.Activate();
        if (draw > 0) line.DrawFunds(new Money(draw, "USD"), "test");
        line.GenerateStatement(CutOff);
        line.ClearUncommittedEvents();
        return line;
    }

    private static DateTime Due(RevolvingCreditAggregate line) => line.State.PaymentDueDate!.Value;

    [Fact]
    public void Payment_AtLeastMinimum_OnDueDate_SettlesStatement()
    {
        var line = LineWithStatement();

        line.ApplyPayment(Guid.NewGuid(), new Money(50m, "USD"), PaymentMethod.Wire, Due(line));

        line.UncommittedEvents.OfType<RevolvingStatementSettled>().Should().ContainSingle();
        line.State.OpenStatements.Should().BeEmpty();
    }

    [Fact]
    public void Payment_BelowMinimum_DoesNotSettle()
    {
        var line = LineWithStatement();

        line.ApplyPayment(Guid.NewGuid(), new Money(49.99m, "USD"), PaymentMethod.Wire, CutOff.AddDays(1));

        line.UncommittedEvents.OfType<RevolvingStatementSettled>().Should().BeEmpty();
        line.State.OpenStatements.Should().ContainSingle();
    }

    [Fact]
    public void Payment_AfterDueDate_DoesNotSettle()
    {
        var line = LineWithStatement();

        line.ApplyPayment(Guid.NewGuid(), new Money(500m, "USD"), PaymentMethod.Wire, Due(line).AddDays(1));

        line.UncommittedEvents.OfType<RevolvingStatementSettled>().Should().BeEmpty();
    }

    [Fact]
    public void Payment_UsesBusinessDate_NotServerClock()
    {
        var line = LineWithStatement();
        // La fecha de negocio es de 2026; el reloj del servidor es posterior al vencimiento.
        line.ApplyPayment(Guid.NewGuid(), new Money(50m, "USD"), PaymentMethod.Wire, CutOff.AddDays(2));

        line.UncommittedEvents.OfType<RevolvingStatementSettled>().Should().ContainSingle();
    }

    [Fact]
    public void StatementWithZeroMinimum_IsBornSettled_AndNeverMissed()
    {
        var line = LineWithStatement(draw: 0m);
        line.ClearUncommittedEvents();

        // Un segundo corte sin deuda genera mínimo 0.
        line.GenerateStatement(CutOff.AddMonths(1));

        line.UncommittedEvents.OfType<RevolvingStatementSettled>().Should().ContainSingle()
            .Which.PaymentId.Should().BeNull();
        line.State.OpenStatements.Should().BeEmpty();
        line.TryRecordMissedPayments(CutOff.AddYears(1)).Should().Be(0);
    }

    [Fact]
    public void MissedPayments_AfterDueDate_EmitsOncePerStatement()
    {
        var line = LineWithStatement();
        var afterDue = Due(line).AddDays(1);

        line.TryRecordMissedPayments(afterDue).Should().Be(1);
        line.TryRecordMissedPayments(afterDue.AddDays(5)).Should().Be(0);

        line.UncommittedEvents.OfType<RevolvingPaymentMissed>().Should().ContainSingle();
        line.State.ConsecutiveMissedPayments.Should().Be(1);
    }

    [Fact]
    public void MissedPayments_OnDueDate_IsNotYetMissed()
    {
        var line = LineWithStatement();

        line.TryRecordMissedPayments(Due(line)).Should().Be(0);
    }

    [Fact]
    public void MissedPayments_SettledStatement_IsNotMissed()
    {
        var line = LineWithStatement();
        line.ApplyPayment(Guid.NewGuid(), new Money(50m, "USD"), PaymentMethod.Wire, CutOff.AddDays(1));

        line.TryRecordMissedPayments(Due(line).AddDays(30)).Should().Be(0);
    }

    [Fact]
    public void LatePayment_AfterMissedRecorded_DoesNotErasePastMiss()
    {
        var line = LineWithStatement();
        line.TryRecordMissedPayments(Due(line).AddDays(1));

        line.ApplyPayment(Guid.NewGuid(), new Money(500m, "USD"), PaymentMethod.Wire, Due(line).AddDays(2));

        line.UncommittedEvents.OfType<RevolvingStatementSettled>().Should().BeEmpty();
        line.State.OpenStatements.Should().ContainSingle().Which.MissedRecorded.Should().BeTrue();
    }

    [Fact]
    public void OldestDaysOverdue_CountsFromOldestMissedStatement()
    {
        var line = LineWithStatement();
        var asOf = Due(line).AddDays(10);
        line.TryRecordMissedPayments(asOf);

        line.OldestDaysOverdue(asOf).Should().Be(10);
    }

    [Fact]
    public void Rehydration_FromEvents_RebuildsOpenStatementsAndMissedState()
    {
        var line = RevolvingCreditAggregate.Create(
            Guid.NewGuid(), new Money(10_000m, "USD"), new InterestRate(24m),
            5m, new Money(25m, "USD"), 15, 21);
        line.Activate();
        line.DrawFunds(new Money(1000m, "USD"), "test");
        line.GenerateStatement(CutOff);
        line.TryRecordMissedPayments(Due(line).AddDays(1));

        var rebuilt = new RevolvingCreditAggregate(null, line.UncommittedEvents);

        rebuilt.State.OpenStatements.Should().ContainSingle().Which.MissedRecorded.Should().BeTrue();
        rebuilt.State.ConsecutiveMissedPayments.Should().Be(1);
    }
}

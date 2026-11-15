using CreditSystem.Domain.Aggregates.LoanContract;
using CreditSystem.Domain.Aggregates.LoanContract.Events;
using CreditSystem.Domain.Enums;
using CreditSystem.Domain.Exceptions;
using CreditSystem.Domain.Services;
using CreditSystem.Domain.Services.Amortization;
using CreditSystem.Domain.ValueObjects;
using FluentAssertions;

namespace CreditSystem.Tests.Domain.Aggregates;

public class LoanRiskClassificationTests
{
    private readonly FrenchAmortizationCalculator _calculator = new();
    private readonly RiskClassificationService _classifier = new();

    private LoanContractAggregate CreateApproved()
    {
        var aggregate = LoanContractAggregate.Create(
            customerId: Guid.NewGuid(),
            principal: new Money(10_000m, "CRC"),
            rate: new InterestRate(12m, RateType.Fixed, 0m, null),
            termMonths: 12,
            amortizationMethod: AmortizationMethod.French,
            calculator: _calculator,
            evaluationMetadata: new Dictionary<string, object>());
        aggregate.ClearUncommittedEvents();
        return aggregate;
    }

    private LoanContractAggregate CreateActive()
    {
        var aggregate = CreateApproved();
        aggregate.Disburse("Transfer", "CR12345");
        aggregate.ConfirmDisbursement("test");
        aggregate.ClearUncommittedEvents();
        return aggregate;
    }

    private static DateTime DaysAfterDue(LoanContractAggregate aggregate, int days) =>
        aggregate.State.NextPaymentDue!.Value.AddDays(days);

    #region Automatic classification

    [Fact]
    public void ClassifyRisk_FirstClassification_EmitsEventWithNullPreviousCategory()
    {
        var aggregate = CreateActive();

        var changed = aggregate.ClassifyRisk(DaysAfterDue(aggregate, 32), _classifier);

        changed.Should().BeTrue();
        var e = aggregate.UncommittedEvents.OfType<LoanRiskCategoryChanged>().Single();
        e.PreviousCategory.Should().BeNull();
        e.NewCategory.Should().Be(LoanRiskCategory.B1);
        e.DaysOverdue.Should().Be(32);
        e.IsManual.Should().BeFalse();
        e.EstimatedProvision.Should().Be(aggregate.State.CurrentBalance.Amount * 0.05m);
        aggregate.State.RiskCategory.Should().Be(LoanRiskCategory.B1);
        aggregate.State.EstimatedProvision.Should().Be(e.EstimatedProvision);
    }

    [Fact]
    public void ClassifyRisk_WhenCategoryChanges_EmitsEventWithPreviousAndNewCategory()
    {
        var aggregate = CreateActive();
        aggregate.ClassifyRisk(DaysAfterDue(aggregate, 10), _classifier);
        aggregate.ClearUncommittedEvents();

        var changed = aggregate.ClassifyRisk(DaysAfterDue(aggregate, 32), _classifier);

        changed.Should().BeTrue();
        var e = aggregate.UncommittedEvents.OfType<LoanRiskCategoryChanged>().Single();
        e.PreviousCategory.Should().Be(LoanRiskCategory.A2);
        e.NewCategory.Should().Be(LoanRiskCategory.B1);
    }

    [Fact]
    public void ClassifyRisk_WhenCategoryUnchanged_EmitsNothing()
    {
        var aggregate = CreateActive();
        aggregate.ClassifyRisk(DaysAfterDue(aggregate, 32), _classifier);
        aggregate.ClearUncommittedEvents();

        var changed = aggregate.ClassifyRisk(DaysAfterDue(aggregate, 40), _classifier);

        changed.Should().BeFalse();
        aggregate.UncommittedEvents.Should().BeEmpty();
    }

    [Fact]
    public void ClassifyRisk_WhenNotYetDue_ClassifiesAsA1()
    {
        var aggregate = CreateActive();

        aggregate.ClassifyRisk(DaysAfterDue(aggregate, -5), _classifier);

        var e = aggregate.UncommittedEvents.OfType<LoanRiskCategoryChanged>().Single();
        e.NewCategory.Should().Be(LoanRiskCategory.A1);
        e.DaysOverdue.Should().Be(0);
        e.EstimatedProvision.Should().Be(0m);
    }

    [Theory]
    [InlineData(1, LoanRiskCategory.A2, 0.005)]
    [InlineData(61, LoanRiskCategory.B2, 0.10)]
    [InlineData(121, LoanRiskCategory.C2, 0.50)]
    [InlineData(181, LoanRiskCategory.D, 0.75)]
    [InlineData(361, LoanRiskCategory.E, 1.00)]
    public void ClassifyRisk_ProvisionFollowsCategoryRate(int days, LoanRiskCategory expected, double rate)
    {
        var aggregate = CreateActive();

        aggregate.ClassifyRisk(DaysAfterDue(aggregate, days), _classifier);

        var e = aggregate.UncommittedEvents.OfType<LoanRiskCategoryChanged>().Single();
        e.NewCategory.Should().Be(expected);
        e.EstimatedProvision.Should().Be(aggregate.State.CurrentBalance.Amount * (decimal)rate);
    }

    [Fact]
    public void ClassifyRisk_WhenApprovedAndNotDisbursed_IsIgnored()
    {
        var aggregate = CreateApproved();

        var changed = aggregate.ClassifyRisk(DateTime.UtcNow.AddYears(1), _classifier);

        changed.Should().BeFalse();
        aggregate.UncommittedEvents.Should().BeEmpty();
        aggregate.State.RiskCategory.Should().BeNull();
    }

    #endregion

    #region Manual reclassification

    [Fact]
    public void ReclassifyRiskManually_Degradation_EmitsManualEvent()
    {
        var aggregate = CreateActive();
        aggregate.ClassifyRisk(DaysAfterDue(aggregate, 10), _classifier);
        aggregate.ClearUncommittedEvents();

        var changed = aggregate.ReclassifyRiskManually(LoanRiskCategory.B1, DaysAfterDue(aggregate, 10));

        changed.Should().BeTrue();
        var e = aggregate.UncommittedEvents.OfType<LoanRiskCategoryChanged>().Single();
        e.IsManual.Should().BeTrue();
        e.PreviousCategory.Should().Be(LoanRiskCategory.A2);
        e.NewCategory.Should().Be(LoanRiskCategory.B1);
        e.EstimatedProvision.Should().Be(aggregate.State.CurrentBalance.Amount * 0.05m);
    }

    [Fact]
    public void ReclassifyRiskManually_Improvement_ThrowsAndEmitsNothing()
    {
        var aggregate = CreateActive();
        aggregate.ClassifyRisk(DaysAfterDue(aggregate, 100), _classifier); // C1
        aggregate.ClearUncommittedEvents();

        var act = () => aggregate.ReclassifyRiskManually(LoanRiskCategory.A2, DaysAfterDue(aggregate, 100));

        act.Should().Throw<DomainException>().WithMessage("*Cannot improve risk category manually*");
        aggregate.UncommittedEvents.Should().BeEmpty();
        aggregate.State.RiskCategory.Should().Be(LoanRiskCategory.C1);
    }

    [Fact]
    public void ReclassifyRiskManually_SameCategory_EmitsNothing()
    {
        var aggregate = CreateActive();
        aggregate.ClassifyRisk(DaysAfterDue(aggregate, 32), _classifier);
        aggregate.ClearUncommittedEvents();

        var changed = aggregate.ReclassifyRiskManually(LoanRiskCategory.B1, DaysAfterDue(aggregate, 32));

        changed.Should().BeFalse();
        aggregate.UncommittedEvents.Should().BeEmpty();
    }

    [Fact]
    public void ReclassifyRiskManually_WithoutPriorCategory_IsAllowed()
    {
        var aggregate = CreateActive();

        var changed = aggregate.ReclassifyRiskManually(LoanRiskCategory.C1, DaysAfterDue(aggregate, 0));

        changed.Should().BeTrue();
        var e = aggregate.UncommittedEvents.OfType<LoanRiskCategoryChanged>().Single();
        e.PreviousCategory.Should().BeNull();
        e.IsManual.Should().BeTrue();
    }

    [Fact]
    public void ReclassifyRiskManually_UsesAggregateBalance_NotAnExternalValue()
    {
        var aggregate = CreateActive();

        aggregate.ReclassifyRiskManually(LoanRiskCategory.E, DaysAfterDue(aggregate, 0));

        aggregate.State.EstimatedProvision.Should().Be(aggregate.State.CurrentBalance.Amount);
    }

    #endregion

    #region Rehydration

    [Fact]
    public void Rehydrate_FromSnapshotWithoutRiskFields_LaterEventCompletesState()
    {
        var aggregate = CreateActive();
        var oldSnapshot = aggregate.State; // RiskCategory / EstimatedProvision son null, como un snapshot antiguo
        oldSnapshot.RiskCategory.Should().BeNull();
        oldSnapshot.EstimatedProvision.Should().BeNull();

        var riskEvent = new LoanRiskCategoryChanged
        {
            AggregateId = aggregate.Id,
            NewCategory = LoanRiskCategory.B2,
            EstimatedProvision = 123m,
            DaysOverdue = 70,
            ClassifiedAt = DateTime.UtcNow,
            Version = oldSnapshot.Version + 1
        };

        var rehydrated = new LoanContractAggregate(oldSnapshot, new[] { riskEvent });

        rehydrated.State.RiskCategory.Should().Be(LoanRiskCategory.B2);
        rehydrated.State.EstimatedProvision.Should().Be(123m);
        rehydrated.State.Version.Should().Be(oldSnapshot.Version + 1);
    }

    #endregion
}

using CreditSystem.Domain.Abstractions.Events;
using CreditSystem.Domain.Aggregates.BusinessDay;
using CreditSystem.Domain.Aggregates.BusinessDay.Events;
using CreditSystem.Domain.Exceptions;
using FluentAssertions;

namespace CreditSystem.Tests.Domain.Aggregates;

public class BusinessDayAggregateTests
{
    private static readonly DateOnly Day0 = new(2026, 11, 16);

    private static BusinessDayAggregate OpenedAt(DateOnly date)
    {
        var a = BusinessDayAggregate.Open(BusinessDayAggregate.DefaultScope, date);
        a.ClearUncommittedEvents();
        return a;
    }

    [Fact]
    public void Open_EmitsBusinessDayOpened_AndSetsCurrentDate()
    {
        var a = BusinessDayAggregate.Open("default", Day0);

        a.IsOpen.Should().BeTrue();
        a.CurrentDate.Should().Be(Day0);
        a.UncommittedEvents.Should().ContainSingle().Which.Should().BeOfType<BusinessDayOpened>();
    }

    [Fact]
    public void StreamIdFor_IsDeterministicPerScope()
    {
        BusinessDayAggregate.StreamIdFor("default").Should().Be(BusinessDayAggregate.StreamIdFor("default"));
        BusinessDayAggregate.StreamIdFor("default").Should().NotBe(BusinessDayAggregate.StreamIdFor("cr-coop"));
        BusinessDayAggregate.Open("default", Day0).Id.Should().Be(BusinessDayAggregate.StreamIdFor("default"));
    }

    [Fact]
    public void AdvanceTo_FutureDate_EmitsEventWithAuditData()
    {
        var a = OpenedAt(Day0);

        a.AdvanceTo(Day0.AddDays(1), "tester", "prueba de devengo");

        a.CurrentDate.Should().Be(Day0.AddDays(1));
        var e = a.UncommittedEvents.Should().ContainSingle().Which.Should().BeOfType<BusinessDateAdvanced>().Subject;
        e.PreviousDate.Should().Be(Day0);
        e.NewDate.Should().Be(Day0.AddDays(1));
        e.AdvancedBy.Should().Be("tester");
        e.Reason.Should().Be("prueba de devengo");
        a.State.LastAdvance!.To.Should().Be(Day0.AddDays(1));
    }

    [Fact]
    public void AdvanceTo_SeveralDaysAtOnce_IsAllowed()
    {
        var a = OpenedAt(Day0);
        a.AdvanceTo(Day0.AddDays(30), "tester", "salto de 30 días");
        a.CurrentDate.Should().Be(Day0.AddDays(30));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void AdvanceTo_SameOrPastDate_IsRejected_WithoutEvents(int offsetDays)
    {
        var a = OpenedAt(Day0);

        var act = () => a.AdvanceTo(Day0.AddDays(offsetDays), "tester", "motivo");

        act.Should().Throw<DomainException>();
        a.UncommittedEvents.Should().BeEmpty();
        a.CurrentDate.Should().Be(Day0);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void AdvanceTo_WithoutReason_IsRejected(string reason)
    {
        var a = OpenedAt(Day0);
        var act = () => a.AdvanceTo(Day0.AddDays(1), "tester", reason);
        act.Should().Throw<DomainException>();
    }

    [Fact]
    public void Rehydrate_RestoresCurrentDateFromEvents()
    {
        var a = BusinessDayAggregate.Open("default", Day0);
        a.AdvanceTo(Day0.AddDays(1), "system", "avance");
        a.AdvanceTo(Day0.AddDays(2), "system", "avance");

        var rehydrated = new BusinessDayAggregate(a.UncommittedEvents);

        rehydrated.CurrentDate.Should().Be(Day0.AddDays(2));
        rehydrated.State.Version.Should().Be(3);
        rehydrated.UncommittedEvents.Should().BeEmpty();
    }
}

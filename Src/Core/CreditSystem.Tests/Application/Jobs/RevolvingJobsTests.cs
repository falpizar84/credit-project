using CreditSystem.Application.Configuration;
using CreditSystem.Application.Job;
using CreditSystem.Domain.Abstractions.EventStore;
using CreditSystem.Domain.Abstractions.Repositories;
using CreditSystem.Domain.Aggregates.RevolvingCredit;
using CreditSystem.Domain.Aggregates.RevolvingCredit.Events;
using CreditSystem.Domain.ValueObjects;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using NSubstitute;

namespace CreditSystem.Tests.Application.Jobs;

public class RevolvingJobsTests
{
    private readonly IRevolvingCreditRepository _repository = Substitute.For<IRevolvingCreditRepository>();

    private static RevolvingCreditAggregate ActiveLine(decimal draw = 1000m)
    {
        var line = RevolvingCreditAggregate.Create(
            Guid.NewGuid(), new Money(10_000m, "USD"), new InterestRate(24m),
            5m, new Money(25m, "USD"), 15, 21);
        line.Activate();
        if (draw > 0) line.DrawFunds(new Money(draw, "USD"), "test");
        line.ClearUncommittedEvents();
        return line;
    }

    private IContractStreamCatalog Catalog(params Guid[] ids) =>
        JobTestSupport.CatalogReturning(ContractStreamTypes.RevolvingCredit, ids);

    #region Interest accrual

    [Fact]
    public async Task Accrual_LineWithBalance_AccruesAndSaves()
    {
        var line = ActiveLine();
        _repository.GetByIdAsync(line.Id, Arg.Any<CancellationToken>()).Returns(line);
        var time = new FixedTimeProvider(line.State.ActivatedAt!.Value.Date.AddDays(2));

        await new RevolvingInterestAccrualJob(Catalog(line.Id), _repository, time,
            NullLogger<RevolvingInterestAccrualJob>.Instance).ExecuteAsync();

        await _repository.Received(1).SaveAsync(line, Arg.Any<CancellationToken>());
        line.UncommittedEvents.OfType<RevolvingInterestAccrued>().Should().ContainSingle();
    }

    [Fact]
    public async Task Accrual_RunTwiceSameDay_DoesNotAccrueTwice()
    {
        var line = ActiveLine();
        _repository.GetByIdAsync(line.Id, Arg.Any<CancellationToken>()).Returns(line);
        var time = new FixedTimeProvider(line.State.ActivatedAt!.Value.Date.AddDays(2));
        var job = new RevolvingInterestAccrualJob(Catalog(line.Id), _repository, time,
            NullLogger<RevolvingInterestAccrualJob>.Instance);

        await job.ExecuteAsync();
        await job.ExecuteAsync();

        line.UncommittedEvents.OfType<RevolvingInterestAccrued>().Should().ContainSingle();
        await _repository.Received(1).SaveAsync(line, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Accrual_LineWithZeroBalance_IsSkipped()
    {
        var line = ActiveLine(draw: 0m);
        _repository.GetByIdAsync(line.Id, Arg.Any<CancellationToken>()).Returns(line);

        await new RevolvingInterestAccrualJob(Catalog(line.Id), _repository,
            new FixedTimeProvider(DateTime.UtcNow.AddDays(3)),
            NullLogger<RevolvingInterestAccrualJob>.Instance).ExecuteAsync();

        await _repository.DidNotReceive().SaveAsync(Arg.Any<RevolvingCreditAggregate>(), Arg.Any<CancellationToken>());
    }

    #endregion

    #region Statement generation

    [Fact]
    public async Task Statement_WhenCutoffReached_GeneratesAndSaves()
    {
        var line = ActiveLine();
        _repository.GetByIdAsync(line.Id, Arg.Any<CancellationToken>()).Returns(line);
        var time = new FixedTimeProvider(line.State.NextStatementDate!.Value.Date);

        await new StatementGenerationJob(Catalog(line.Id), _repository, time,
            NullLogger<StatementGenerationJob>.Instance).ExecuteAsync();

        await _repository.Received(1).SaveAsync(line, Arg.Any<CancellationToken>());
        line.UncommittedEvents.OfType<StatementGenerated>().Should().ContainSingle();
    }

    [Fact]
    public async Task Statement_BeforeCutoff_IsSkipped()
    {
        var line = ActiveLine();
        _repository.GetByIdAsync(line.Id, Arg.Any<CancellationToken>()).Returns(line);
        var time = new FixedTimeProvider(line.State.NextStatementDate!.Value.Date.AddDays(-1));

        await new StatementGenerationJob(Catalog(line.Id), _repository, time,
            NullLogger<StatementGenerationJob>.Instance).ExecuteAsync();

        await _repository.DidNotReceive().SaveAsync(Arg.Any<RevolvingCreditAggregate>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Statement_RunTwiceSameDay_GeneratesOnlyOnce()
    {
        var line = ActiveLine();
        _repository.GetByIdAsync(line.Id, Arg.Any<CancellationToken>()).Returns(line);
        var time = new FixedTimeProvider(line.State.NextStatementDate!.Value.Date);
        var job = new StatementGenerationJob(Catalog(line.Id), _repository, time,
            NullLogger<StatementGenerationJob>.Instance);

        await job.ExecuteAsync();
        await job.ExecuteAsync();

        line.UncommittedEvents.OfType<StatementGenerated>().Should().ContainSingle();
    }

    #endregion

    #region Payment missed

    private static RevolvingCreditAggregate LineWithStatement()
    {
        var line = ActiveLine();
        line.GenerateStatement(new DateTime(2026, 3, 15));
        line.ClearUncommittedEvents();
        return line;
    }

    private RevolvingPaymentMissedJob MissedJob(RevolvingCreditAggregate line, DateTime asOf) =>
        new(Catalog(line.Id), _repository, Options.Create(new RevolvingLateFeeConfiguration { DaysToFreeze = 30 }),
            new FixedTimeProvider(asOf), NullLogger<RevolvingPaymentMissedJob>.Instance);

    [Fact]
    public async Task Missed_StatementPastDue_EmitsMissedAndSaves()
    {
        var line = LineWithStatement();
        _repository.GetByIdAsync(line.Id, Arg.Any<CancellationToken>()).Returns(line);

        await MissedJob(line, line.State.PaymentDueDate!.Value.AddDays(1)).ExecuteAsync();

        line.UncommittedEvents.OfType<RevolvingPaymentMissed>().Should().ContainSingle();
        await _repository.Received(1).SaveAsync(line, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Missed_RunTwice_RecordsOnlyOnce()
    {
        var line = LineWithStatement();
        _repository.GetByIdAsync(line.Id, Arg.Any<CancellationToken>()).Returns(line);
        var job = MissedJob(line, line.State.PaymentDueDate!.Value.AddDays(1));

        await job.ExecuteAsync();
        await job.ExecuteAsync();

        line.UncommittedEvents.OfType<RevolvingPaymentMissed>().Should().ContainSingle();
    }

    [Fact]
    public async Task Missed_StatementNotYetDue_IsSkipped()
    {
        var line = LineWithStatement();
        _repository.GetByIdAsync(line.Id, Arg.Any<CancellationToken>()).Returns(line);

        await MissedJob(line, line.State.PaymentDueDate!.Value).ExecuteAsync();

        await _repository.DidNotReceive().SaveAsync(Arg.Any<RevolvingCreditAggregate>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Missed_FarOverdue_FreezesActiveLine()
    {
        var line = LineWithStatement();
        _repository.GetByIdAsync(line.Id, Arg.Any<CancellationToken>()).Returns(line);

        await MissedJob(line, line.State.PaymentDueDate!.Value.AddDays(30)).ExecuteAsync();

        line.State.Status.Should().Be(CreditSystem.Domain.Enums.RevolvingCreditStatus.Frozen);
    }

    [Fact]
    public async Task Missed_ErrorOnOneLine_DoesNotStopTheRun()
    {
        var bad = LineWithStatement();
        var good = LineWithStatement();
        _repository.GetByIdAsync(bad.Id, Arg.Any<CancellationToken>())
            .Returns<RevolvingCreditAggregate?>(_ => throw new InvalidOperationException("boom"));
        _repository.GetByIdAsync(good.Id, Arg.Any<CancellationToken>()).Returns(good);
        var job = new RevolvingPaymentMissedJob(
            JobTestSupport.CatalogReturning(ContractStreamTypes.RevolvingCredit, bad.Id, good.Id), _repository,
            Options.Create(new RevolvingLateFeeConfiguration { DaysToFreeze = 30 }),
            new FixedTimeProvider(good.State.PaymentDueDate!.Value.AddDays(1)),
            NullLogger<RevolvingPaymentMissedJob>.Instance);

        await job.ExecuteAsync();

        good.UncommittedEvents.OfType<RevolvingPaymentMissed>().Should().ContainSingle();
    }

    #endregion
}

using CreditSystem.Domain.Abstractions;
using CreditSystem.Domain.Abstractions.EventStore;
using CreditSystem.Domain.Abstractions.Repositories;
using CreditSystem.Domain.Abstractions.Services;
using CreditSystem.Domain.Aggregates.BusinessDay;
using CreditSystem.Domain.Aggregates.LoanContract;
using CreditSystem.Domain.Aggregates.LoanContract.Events;
using CreditSystem.Domain.Enums;
using CreditSystem.Domain.Services.Amortization;
using CreditSystem.Domain.ValueObjects;
using CreditSystem.Infrastructure.BusinessDate;
using CreditSystem.Infrastructure.EventStore;
using CreditSystem.Infrastructure.Repositories;
using CreditSystem.Tests.Application.Jobs;
using Dapper;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace CreditSystem.Tests.Integration;

/// <summary>
/// D-08 contra Postgres real: la fecha contable vive en el stream BusinessDay, se abre una sola vez, avanza solo
/// hacia adelante con concurrencia optimista, y los préstamos operan con ella.
/// </summary>
[Collection(PostgresCollection.Name)]
public class BusinessDateIntegrationTests
{
    private static readonly DateTime RealNow = new(2026, 11, 16, 15, 0, 0, DateTimeKind.Utc);
    private readonly PostgresIntegrationFixture _db;

    public BusinessDateIntegrationTests(PostgresIntegrationFixture db) => _db = db;

    private sealed class Harness
    {
        public required ServiceProvider Services { get; init; }
        public required FixedTimeProvider Clock { get; init; }
        public IServiceScope NewScope() => Services.CreateScope();
    }

    /// <summary>Contenedor con los servicios reales de fecha contable sobre una base (y un stream) propios.</summary>
    private Harness Build(BusinessDateAdvanceMode mode = BusinessDateAdvanceMode.Manual)
    {
        var clock = new FixedTimeProvider(RealNow);
        var cs = _db.ConnectionString;
        var s = new ServiceCollection();
        s.AddSingleton<TimeProvider>(clock);
        s.AddLogging();
        s.AddSingleton<IEventSerializer, JsonEventSerializer>();
        s.AddSingleton<IHashGenerator, Sha256HashGenerator>();
        s.AddScoped<IEventStore>(sp => new PostgresEventStore(cs, sp.GetRequiredService<IEventSerializer>(),
            sp.GetRequiredService<IHashGenerator>(), NullLogger<PostgresEventStore>.Instance));
        s.Configure<BusinessDateOptions>(o => { o.AdvanceMode = mode; o.CutoffUtcOffsetHours = -6; o.CacheSeconds = 0; });
        s.AddSingleton<BusinessDateCache>();
        s.AddScoped<IBusinessDayRepository, BusinessDayRepository>();
        s.AddScoped<IBusinessDateProvider, BusinessDateProvider>();
        s.AddScoped<ILoanContractRepository, LoanContractRepository>();
        return new Harness { Services = s.BuildServiceProvider(), Clock = clock };
    }

    private async Task ResetBusinessDayAsync()
    {
        await using var c = await _db.OpenAsync();
        var id = BusinessDayAggregate.StreamIdFor(BusinessDayAggregate.DefaultScope);
        await c.ExecuteAsync("DELETE FROM event_outbox WHERE event_id IN (SELECT id FROM stored_events WHERE stream_id = @id)", new { id });
        await c.ExecuteAsync("DELETE FROM stored_events WHERE stream_id = @id", new { id });
        await c.ExecuteAsync("DELETE FROM event_streams WHERE stream_id = @id", new { id });
    }

    private async Task<int> BusinessDayEventCountAsync()
    {
        await using var c = await _db.OpenAsync();
        return await c.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM stored_events WHERE stream_id = @id",
            new { id = BusinessDayAggregate.StreamIdFor(BusinessDayAggregate.DefaultScope) });
    }

    [PostgresFact]
    public async Task FirstRead_OpensTheBusinessDay_WithTheCostaRicaDateOfTheClock()
    {
        await ResetBusinessDayAsync();
        var h = Build();
        using var scope = h.NewScope();

        // 15:00 UTC del 16-nov = 09:00 del 16-nov en Costa Rica
        var date = await scope.ServiceProvider.GetRequiredService<IBusinessDateProvider>().GetAsync();

        date.Should().Be(new DateOnly(2026, 11, 16));
        (await BusinessDayEventCountAsync()).Should().Be(1);
    }

    [PostgresFact]
    public async Task Cutoff_IsMidnightInCostaRica_NotMidnightUtc()
    {
        await ResetBusinessDayAsync();
        var h = Build();
        h.Clock.Set(new DateTime(2026, 11, 17, 3, 0, 0, DateTimeKind.Utc)); // 21:00 del 16-nov en Costa Rica

        using var scope = h.NewScope();
        var date = await scope.ServiceProvider.GetRequiredService<IBusinessDateProvider>().GetAsync();

        date.Should().Be(new DateOnly(2026, 11, 16));
    }

    [PostgresFact]
    public async Task ConcurrentFirstReads_OpenTheBusinessDayOnlyOnce()
    {
        await ResetBusinessDayAsync();
        var h = Build();

        var dates = await Task.WhenAll(Enumerable.Range(0, 8).Select(async _ =>
        {
            using var scope = h.NewScope();
            return await scope.ServiceProvider.GetRequiredService<IBusinessDateProvider>().GetAsync();
        }));

        dates.Distinct().Should().ContainSingle();
        (await BusinessDayEventCountAsync()).Should().Be(1);
    }

    [PostgresFact]
    public async Task Advance_IsVisibleToTheProvider_AndBackwardIsRejected()
    {
        await ResetBusinessDayAsync();
        var h = Build();
        using var scope = h.NewScope();
        var provider = scope.ServiceProvider.GetRequiredService<IBusinessDateProvider>();
        var repo = scope.ServiceProvider.GetRequiredService<IBusinessDayRepository>();
        var start = await provider.GetAsync();

        var agg = (await repo.GetAsync(BusinessDayAggregate.DefaultScope))!;
        agg.AdvanceTo(start.AddDays(30), "tester", "salto de prueba");
        await repo.SaveAsync(agg);

        (await provider.GetAsync()).Should().Be(start.AddDays(30));

        var again = (await repo.GetAsync(BusinessDayAggregate.DefaultScope))!;
        var backwards = () => again.AdvanceTo(start, "tester", "retroceso");
        backwards.Should().Throw<CreditSystem.Domain.Exceptions.DomainException>();
    }

    [PostgresFact]
    public async Task ConcurrentAdvances_OnlyOneWins()
    {
        await ResetBusinessDayAsync();
        var h = Build();
        using var scope = h.NewScope();
        var repo = scope.ServiceProvider.GetRequiredService<IBusinessDayRepository>();
        var start = await scope.ServiceProvider.GetRequiredService<IBusinessDateProvider>().GetAsync();

        var a = (await repo.GetAsync(BusinessDayAggregate.DefaultScope))!;
        var b = (await repo.GetAsync(BusinessDayAggregate.DefaultScope))!;
        a.AdvanceTo(start.AddDays(1), "a", "primero");
        b.AdvanceTo(start.AddDays(1), "b", "segundo");

        await repo.SaveAsync(a);
        var second = async () => await repo.SaveAsync(b);

        await second.Should().ThrowAsync<ConcurrencyException>();
        (await BusinessDayEventCountAsync()).Should().Be(2); // apertura + un solo avance
    }

    [PostgresFact]
    public async Task Loan_OperatesAtTheBusinessDate_AndAccruesOneDayAfterAdvancing()
    {
        await ResetBusinessDayAsync();
        var h = Build();
        using var scope = h.NewScope();
        var provider = scope.ServiceProvider.GetRequiredService<IBusinessDateProvider>();
        var businessDays = scope.ServiceProvider.GetRequiredService<IBusinessDayRepository>();
        var loans = scope.ServiceProvider.GetRequiredService<ILoanContractRepository>();
        var d0 = await provider.GetAsync();

        // Crear, desembolsar y confirmar el día D0
        var loan = LoanContractAggregate.Create(
            Guid.NewGuid(), new Money(100_000m, "CRC"), new InterestRate(12m, RateType.Fixed, 0m, null), 12,
            AmortizationMethod.French, new FrenchAmortizationCalculator(), new Dictionary<string, object>(),
            businessDate: d0.ToDateTime(TimeOnly.MinValue));
        loan.Disburse("WIRE", "CR1");
        loan.ConfirmDisbursement("test");
        await loans.SaveAsync(loan);

        // El mismo día contable no devenga
        var sameDay = (await loans.GetByIdAsync(loan.Id))!;
        sameDay.BusinessDate.Date.Should().Be(d0.ToDateTime(TimeOnly.MinValue));
        sameDay.TryAccrueInterest(sameDay.BusinessDate).Should().BeFalse();

        // Avanza la fecha contable un día y devenga
        var agg = (await businessDays.GetAsync(BusinessDayAggregate.DefaultScope))!;
        agg.AdvanceTo(d0.AddDays(1), "tester", "día siguiente");
        await businessDays.SaveAsync(agg);

        var nextDay = (await loans.GetByIdAsync(loan.Id))!;
        nextDay.TryAccrueInterest(nextDay.BusinessDate).Should().BeTrue();
        await loans.SaveAsync(nextDay);

        var reloaded = (await loans.GetByIdAsync(loan.Id))!;
        reloaded.State.LastInterestAccrualDate!.Value.Date.Should().Be(d0.AddDays(1).ToDateTime(TimeOnly.MinValue));
        var accrued = reloaded.State.AccruedInterest.Amount;
        accrued.Should().Be(new InterestRate(12m, RateType.Fixed, 0m, null)
            .CalculateDailyInterest(new Money(100_000m, "CRC")).Amount);

        // Los eventos guardan la fecha contable junto a la hora real
        await using var c = await _db.OpenAsync();
        var row = await c.QuerySingleAsync<(string? BusinessDate, DateTime OccurredAt)>(
            @"SELECT event_data->>'businessDate' AS BusinessDate, occurred_at AS OccurredAt
              FROM stored_events WHERE stream_id = @id AND event_type = 'InterestAccrued'", new { id = loan.Id });
        row.BusinessDate.Should().StartWith(d0.AddDays(1).ToString("yyyy-MM-dd"));
    }

    [PostgresFact]
    public async Task Worker_ManualMode_DoesNotAdvance()
    {
        await ResetBusinessDayAsync();
        var h = Build(BusinessDateAdvanceMode.Manual);
        using var scope = h.NewScope();
        var start = await scope.ServiceProvider.GetRequiredService<IBusinessDateProvider>().GetAsync();
        h.Clock.Set(RealNow.AddDays(5));

        var worker = NewWorker(h, BusinessDateAdvanceMode.Manual);
        await worker.StartAsync(CancellationToken.None);
        await Task.Delay(300);
        await worker.StopAsync(CancellationToken.None);

        using var after = h.NewScope();
        (await after.ServiceProvider.GetRequiredService<IBusinessDateProvider>().GetAsync()).Should().Be(start);
    }

    [PostgresFact]
    public async Task Worker_FollowSystemClock_CatchesUpDayByDay_AfterDowntime()
    {
        await ResetBusinessDayAsync();
        var h = Build(BusinessDateAdvanceMode.FollowSystemClock);
        using var scope = h.NewScope();
        var start = await scope.ServiceProvider.GetRequiredService<IBusinessDateProvider>().GetAsync();
        h.Clock.Set(RealNow.AddDays(3)); // el servicio estuvo apagado 3 días

        await NewWorker(h, BusinessDateAdvanceMode.FollowSystemClock).AdvanceToSystemDateAsync(CancellationToken.None);

        using var after = h.NewScope();
        (await after.ServiceProvider.GetRequiredService<IBusinessDateProvider>().GetAsync()).Should().Be(start.AddDays(3));
        (await BusinessDayEventCountAsync()).Should().Be(4); // apertura + un avance por día, sin saltos
    }

    [PostgresFact]
    public async Task Worker_FollowSystemClock_NeverMovesBackward_WhenDateWasAdvancedManually()
    {
        await ResetBusinessDayAsync();
        var h = Build(BusinessDateAdvanceMode.FollowSystemClock);
        using var scope = h.NewScope();
        var repo = scope.ServiceProvider.GetRequiredService<IBusinessDayRepository>();
        var start = await scope.ServiceProvider.GetRequiredService<IBusinessDateProvider>().GetAsync();
        var agg = (await repo.GetAsync(BusinessDayAggregate.DefaultScope))!;
        agg.AdvanceTo(start.AddDays(30), "tester", "prueba");
        await repo.SaveAsync(agg);

        await NewWorker(h, BusinessDateAdvanceMode.FollowSystemClock).AdvanceToSystemDateAsync(CancellationToken.None);

        using var after = h.NewScope();
        (await after.ServiceProvider.GetRequiredService<IBusinessDateProvider>().GetAsync()).Should().Be(start.AddDays(30));
    }

    private static BusinessDateAdvanceWorker NewWorker(Harness h, BusinessDateAdvanceMode mode) =>
        new(h.Services.GetRequiredService<IServiceScopeFactory>(),
            Options.Create(new BusinessDateOptions { AdvanceMode = mode, CutoffUtcOffsetHours = -6, WorkerIntervalSeconds = 1, CacheSeconds = 0 }),
            h.Clock,
            NullLogger<BusinessDateAdvanceWorker>.Instance);
}

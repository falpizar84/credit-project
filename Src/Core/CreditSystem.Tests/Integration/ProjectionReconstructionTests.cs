using CreditSystem.Domain.Abstractions.Services;
using CreditSystem.Infrastructure.BusinessDate;
using CreditSystem.Domain.Abstractions;
using CreditSystem.Application.Configuration;
using CreditSystem.Infrastructure.Projections;
using System.Text.Json;
using System.Text.Json.Nodes;
using CreditSystem.Application.Job;
using CreditSystem.Domain.Abstractions.EventStore;
using CreditSystem.Domain.Abstractions.Projections;
using CreditSystem.Domain.Abstractions.Repositories;
using CreditSystem.Domain.Services;
using CreditSystem.Domain.Aggregates.LoanContract;
using CreditSystem.Domain.Enums;
using CreditSystem.Domain.Services.Amortization;
using CreditSystem.Domain.ValueObjects;
using CreditSystem.Infrastructure.EventStore;
using CreditSystem.Infrastructure.Projectors;
using CreditSystem.Infrastructure.Repositories;
using CreditSystem.Infrastructure.Workers;
using Dapper;
using FluentAssertions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Npgsql;
using Xunit.Abstractions;

namespace CreditSystem.Tests.Integration;

/// <summary>
/// D-00, tarea 9.3: los jobs deciden solo con eventos, así que vaciar las proyecciones no cambia lo que emiten;
/// y reconstruir las proyecciones desde cero deja las mismas tablas que mantener las proyecciones al día.
/// Usa dos copias desechables de la base indicada en CREDIT_TEST_TEMPLATE_DB (por defecto credit_railway).
/// </summary>
public class ProjectionReconstructionTests
{
    private static readonly DateTime FixedNow = new(2026, 11, 15, 12, 0, 0, DateTimeKind.Utc);
    private readonly ITestOutputHelper _output;

    public ProjectionReconstructionTests(ITestOutputHelper output) => _output = output;

    private sealed class FixedTimeProvider(DateTime utc) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => new(utc, TimeSpan.Zero);
    }

    private sealed class ScratchCopy : IAsyncDisposable
    {
        private readonly string _admin;
        public string Name { get; } = $"credit_it_{Guid.NewGuid():N}";
        public string ConnectionString { get; }

        private ScratchCopy(string admin, string template)
        {
            _admin = admin;
            ConnectionString = new NpgsqlConnectionStringBuilder(admin) { Database = Name }.ConnectionString;
            using var c = new NpgsqlConnection(admin);
            c.Execute($"CREATE DATABASE \"{Name}\" TEMPLATE \"{template}\"");
        }

        public static ScratchCopy Create()
        {
            var admin = Environment.GetEnvironmentVariable(PostgresIntegrationFixture.AdminEnvVar)!;
            var template = Environment.GetEnvironmentVariable("CREDIT_TEST_TEMPLATE_DB") ?? "credit_railway";
            return new ScratchCopy(admin, template);
        }

        public async ValueTask DisposeAsync()
        {
            NpgsqlConnection.ClearAllPools();
            await using var c = new NpgsqlConnection(_admin);
            await c.ExecuteAsync($"DROP DATABASE IF EXISTS \"{Name}\" WITH (FORCE)");
        }
    }

    private sealed record InstRow(int N, string Status, decimal Scheduled, decimal LateFeePending, decimal PenaltyInterestPending);

    private static string RepoFile(string relative)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "CreditBackend.sln")))
            dir = dir.Parent;
        return Path.Combine(dir!.FullName, relative);
    }

    private sealed class XunitLoggerProvider(ITestOutputHelper o) : ILoggerProvider
    {
        public ILogger CreateLogger(string c) => new L(o, c);
        public void Dispose() { }
        private sealed class L(ITestOutputHelper o, string c) : ILogger
        {
            public IDisposable? BeginScope<TState>(TState s) where TState : notnull => null;
            public bool IsEnabled(LogLevel l) => l >= LogLevel.Information;
            public void Log<TState>(LogLevel l, EventId e, TState st, Exception? ex, Func<TState, Exception?, string> f)
            { try { o.WriteLine($"[{l}] {c.Split('.').Last()}: {f(st, ex)} {ex?.Message}"); } catch { } }
        }
    }

    private ServiceProvider Build(string cs)
    {
        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["ConnectionStrings:CreditDb"] = cs })
            .Build();

        var s = new ServiceCollection();
        s.AddLogging(b => b.ClearProviders().AddProvider(new XunitLoggerProvider(_output)).SetMinimumLevel(LogLevel.Information));
        s.AddSingleton<IConfiguration>(config);
        s.AddSingleton<TimeProvider>(new FixedTimeProvider(FixedNow));
        s.AddSingleton<IEventSerializer, JsonEventSerializer>();
        s.AddSingleton<IHashGenerator, Sha256HashGenerator>();
        s.AddScoped<IEventStore>(sp => new PostgresEventStore(cs, sp.GetRequiredService<IEventSerializer>(),
            sp.GetRequiredService<IHashGenerator>(), sp.GetRequiredService<ILogger<PostgresEventStore>>()));
        s.AddScoped<IContractStreamCatalog>(_ => new PostgresContractStreamCatalog(cs));
        // D-08: los jobs toman la fecha del stream BusinessDay, que el proveedor abre con la fecha del reloj fijo.
        s.Configure<BusinessDateOptions>(o => { o.AdvanceMode = BusinessDateAdvanceMode.Manual; o.CutoffUtcOffsetHours = 0; });
        s.AddSingleton<BusinessDateCache>();
        s.AddScoped<IBusinessDayRepository, BusinessDayRepository>();
        s.AddScoped<IBusinessDateProvider, BusinessDateProvider>();
        s.AddScoped<ILoanContractRepository, LoanContractRepository>();
        s.AddScoped<IRevolvingCreditRepository, RevolvingCreditRepository>();
        s.AddScoped<IUnderwritingPolicyRepository>(_ => new UnderwritingPolicyRepository(cs));
        s.AddScoped<ICreditProductRepository>(_ => new CreditProductRepository(cs));
        s.AddScoped<IReferenceRateRepository, ReferenceRateRepository>();
        s.AddScoped<RiskClassificationService>();
        s.Configure<LateFeeConfiguration>(_ => { });
        s.Configure<RevolvingLateFeeConfiguration>(_ => { });

        s.AddScoped<InterestAccrualJob>();
        s.AddScoped<PaymentMissedJob>();
        s.AddScoped<RiskClassificationJob>();
        s.AddScoped<RateAdjustmentJob>();
        s.AddScoped<RevolvingInterestAccrualJob>();
        s.AddScoped<StatementGenerationJob>();
        s.AddScoped<RevolvingPaymentMissedJob>();

        s.AddSingleton<IProjectionStore>(sp => new PostgresProjectionStore(cs, sp.GetRequiredService<ILogger<PostgresProjectionStore>>()));
        s.AddScoped<ICustomerReadRepository>(_ => new CustomerReadRepository(cs));
        s.AddScoped<IProjection, LoanSummaryProjector>();
        s.AddScoped<IProjection, LoanInstallmentsProjector>();
        s.AddScoped<IProjection, DelinquentLoansProjector>();
        s.AddScoped<IProjection, PaymentHistoryProjector>();
        s.AddScoped<IProjection, LoanPortfolioProjector>();
        s.AddScoped<IProjection, PendingDisbursementsProjector>();
        s.AddScoped<IProjection, RevolvingCreditSummaryProjector>();
        s.AddScoped<IProjection, PaymentTrackingProjector>();
        s.AddScoped<IProjection, SocialCapitalProjector>();
        s.AddScoped<IProjectionCheckpointRepository>(_ => new ProjectionCheckpointRepository(cs));
        s.AddScoped<IProjectionFailureRepository>(_ => new ProjectionFailureRepository(cs));
        return s.BuildServiceProvider();
    }

    private static async Task RunJobsAsync(ServiceProvider root)
    {
        using var scope = root.CreateScope();
        var sp = scope.ServiceProvider;
        await sp.GetRequiredService<InterestAccrualJob>().ExecuteAsync();
        await sp.GetRequiredService<PaymentMissedJob>().ExecuteAsync();
        await sp.GetRequiredService<RiskClassificationJob>().ExecuteAsync();
        await sp.GetRequiredService<RateAdjustmentJob>().ExecuteAsync();
        await sp.GetRequiredService<RevolvingInterestAccrualJob>().ExecuteAsync();
        await sp.GetRequiredService<StatementGenerationJob>().ExecuteAsync();
        await sp.GetRequiredService<RevolvingPaymentMissedJob>().ExecuteAsync();
    }

    private static async Task TruncateProjectionsAsync(string cs)
    {
        await using var c = new NpgsqlConnection(cs);
        var rm = await c.QueryAsync<string>(
            "SELECT table_name FROM information_schema.tables WHERE table_schema='public' AND table_name LIKE 'rm\\_%'");
        foreach (var t in rm) await c.ExecuteAsync($"TRUNCATE TABLE \"{t}\"");
        await c.ExecuteAsync("TRUNCATE TABLE projection_checkpoints, projection_failures");
    }

    private static async Task CatchUpProjectionsAsync(ServiceProvider root, string cs)
    {
        var worker = new ProjectionDispatcherWorker(
            root.GetRequiredService<IServiceScopeFactory>(),
            root.GetRequiredService<IEventSerializer>(),
            Options.Create(new ProjectionDispatcherOptions { IntervalSeconds = 1, BatchSize = 500 }),
            NullLogger<ProjectionDispatcherWorker>.Instance);

        await worker.StartAsync(CancellationToken.None);
        try
        {
            await using var c = new NpgsqlConnection(cs);
            var deadline = DateTime.UtcNow.AddSeconds(360); // la base remota proyecta ~1 evento/s por proyector; el job de mora emite cientos sobre los datos E2E
            while (DateTime.UtcNow < deadline)
            {
                var max = await c.ExecuteScalarAsync<long>("SELECT COALESCE(MAX(sequence),0) FROM stored_events");
                var behind = await c.ExecuteScalarAsync<int>(
                    "SELECT COUNT(*) FROM projection_checkpoints WHERE last_sequence < @max", new { max });
                var projectors = await c.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM projection_checkpoints");
                if (projectors >= 8 && behind == 0) return;
                await Task.Delay(500);
            }
            var failures = (await c.QueryAsync<string>(
                "SELECT projector_name || ' / ' || event_type || ': ' || LEFT(error_message, 300) FROM projection_failures ORDER BY id LIMIT 5")).ToList();
            var max2 = await c.ExecuteScalarAsync<long>("SELECT COALESCE(MAX(sequence),0) FROM stored_events");
            var cps = (await c.QueryAsync<string>("SELECT projector_name || '=' || last_sequence FROM projection_checkpoints ORDER BY projector_name")).ToList();
            throw new TimeoutException($"Los proyectores no alcanzaron el final del log a tiempo (max={max2}; checkpoints: {string.Join(", ", cps)}). Fallos de proyección: "
                + (failures.Count == 0 ? "(ninguno)" : string.Join(" | ", failures)));
        }
        finally
        {
            await worker.StopAsync(CancellationToken.None);
        }
    }

    private static readonly HashSet<string> IgnoredEventKeys = new(StringComparer.OrdinalIgnoreCase) { "eventId", "occurredAt" };

    private static async Task<List<string>> EmittedEventsAsync(string cs, long afterSequence)
    {
        await using var c = new NpgsqlConnection(cs);
        var rows = await c.QueryAsync<(Guid StreamId, int Version, string Type, string Data)>(
            "SELECT stream_id, version, event_type, event_data::text FROM stored_events WHERE sequence > @a",
            new { a = afterSequence });
        return rows.Select(r =>
        {
            var node = JsonNode.Parse(r.Data)!.AsObject();
            foreach (var k in IgnoredEventKeys) node.Remove(k);
            return $"{r.StreamId}|{r.Version}|{r.Type}|{node.ToJsonString()}";
        }).OrderBy(x => x, StringComparer.Ordinal).ToList();
    }

    private static readonly HashSet<string> IgnoredColumns = new(StringComparer.OrdinalIgnoreCase)
        { "updated_at", "created_at", "last_updated_at", "last_updated" };

    private static async Task<Dictionary<string, List<string>>> SnapshotProjectionsAsync(string cs)
    {
        await using var c = new NpgsqlConnection(cs);
        var tables = (await c.QueryAsync<string>(
            "SELECT table_name FROM information_schema.tables WHERE table_schema='public' AND table_name LIKE 'rm\\_%' ORDER BY 1")).ToList();
        var result = new Dictionary<string, List<string>>();
        foreach (var t in tables)
        {
            var rows = await c.QueryAsync<string>($"SELECT row_to_json(x)::text FROM \"{t}\" x");
            result[t] = rows.Select(r =>
            {
                var o = JsonNode.Parse(r)!.AsObject();
                foreach (var k in o.Select(p => p.Key).Where(IgnoredColumns.Contains).ToList()) o.Remove(k);
                return o.ToJsonString();
            }).OrderBy(x => x, StringComparer.Ordinal).ToList();
        }
        return result;
    }

    [PostgresFact]
    public async Task Jobs_EmitSameEvents_WithEmptyProjections_AndRebuildMatchesMaintainedProjections()
    {
        await using var populated = ScratchCopy.Create();
        await using var emptied = ScratchCopy.Create();

        // Los datos de E2E antiguos traen event_streams.version atrasada; se repara con la migración real.
        var repair = File.ReadAllText(RepoFile("Src/Core/CreditSystem.Infrastructure/Migrations/20261115_RepairStreamVersionDrift.sql"));
        foreach (var db in new[] { populated, emptied })
            await using (var c = new NpgsqlConnection(db.ConnectionString))
                await c.ExecuteAsync(repair);

        long baseline;
        await using (var c = new NpgsqlConnection(emptied.ConnectionString))
            baseline = await c.ExecuteScalarAsync<long>("SELECT COALESCE(MAX(sequence),0) FROM stored_events");

        await using var pRoot = Build(populated.ConnectionString);
        await using var eRoot = Build(emptied.ConnectionString);

        // Ambas empiezan sin proyecciones. La "poblada" las reconstruye antes de los jobs (así no arrastra valores
        // heredados que nunca tuvieron eventos, p. ej. riesgo escrito directo por el job anterior); la "vacía" las
        // deja vacías mientras corren los jobs.
        await TruncateProjectionsAsync(populated.ConnectionString);
        await TruncateProjectionsAsync(emptied.ConnectionString);
        await CatchUpProjectionsAsync(pRoot, populated.ConnectionString);

        // 1. Mismos jobs, mismo reloj: con proyecciones pobladas y con proyecciones vacías.
        await RunJobsAsync(pRoot);
        await RunJobsAsync(eRoot);

        var fromPopulated = await EmittedEventsAsync(populated.ConnectionString, baseline);
        var fromEmptied = await EmittedEventsAsync(emptied.ConnectionString, baseline);
        _output.WriteLine($"Eventos emitidos por los jobs: poblada={fromPopulated.Count}, vacía={fromEmptied.Count}");
        fromEmptied.Should().Equal(fromPopulated, "los jobs deciden solo con eventos, no con proyecciones");

        // 2. Proyecciones: la poblada se pone al día; la vacía se reconstruye desde cero.
        await CatchUpProjectionsAsync(pRoot, populated.ConnectionString);
        await CatchUpProjectionsAsync(eRoot, emptied.ConnectionString);

        await using (var c = new NpgsqlConnection(emptied.ConnectionString))
            (await c.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM projection_failures WHERE resolved = false")).Should().Be(0);

        var maintained = await SnapshotProjectionsAsync(populated.ConnectionString);
        var rebuilt = await SnapshotProjectionsAsync(emptied.ConnectionString);

        foreach (var table in maintained.Keys.Union(rebuilt.Keys).OrderBy(x => x))
        {
            var a = maintained.GetValueOrDefault(table) ?? new();
            var b = rebuilt.GetValueOrDefault(table) ?? new();
            _output.WriteLine($"{table,-34} mantenida={a.Count} reconstruida={b.Count} {(a.SequenceEqual(b) ? "IGUAL" : "DIFERENTE")}");
        }
        foreach (var table in maintained.Keys.OrderBy(x => x))
        {
            var a = maintained[table]; var b = rebuilt[table];
            for (var i = 0; i < Math.Min(a.Count, b.Count); i++)
            {
                if (a[i] == b[i]) continue;
                var ja = JsonNode.Parse(a[i])!.AsObject(); var jb = JsonNode.Parse(b[i])!.AsObject();
                foreach (var k in ja.Select(p => p.Key))
                    if (ja[k]?.ToJsonString() != jb[k]?.ToJsonString())
                        _output.WriteLine($"  DIFF {table}[{i}].{k}: mantenida={ja[k]?.ToJsonString()} reconstruida={jb[k]?.ToJsonString()}");
            }
        }
        foreach (var table in maintained.Keys.OrderBy(x => x))
            rebuilt[table].Should().Equal(maintained[table], $"{table}: reconstruir debe dar lo mismo que mantener al día");
    }

    /// <summary>
    /// installment-level-delinquency: un préstamo que cae en mora, paga parcial, sale de mora y abona a capital
    /// proyecta el estado, el historial y el recálculo del plan, y reconstruir da las mismas tablas.
    /// </summary>
    [PostgresFact]
    public async Task PastDueLifecycle_ProjectsStatusHistoryAndPlan_AndRebuildsIdentically()
    {
        await using var db = ScratchCopy.Create();
        await using (var c = new NpgsqlConnection(db.ConnectionString))
            await c.ExecuteAsync("TRUNCATE TABLE event_outbox, stored_events, event_streams, event_snapshots RESTART IDENTITY CASCADE");
        await TruncateProjectionsAsync(db.ConnectionString);
        await using var root = Build(db.ConnectionString);

        var day0 = new DateTime(2026, 3, 10, 0, 0, 0, DateTimeKind.Utc);
        var loanId = Guid.Empty;

        async Task Do(DateTime date, Action<LoanContractAggregate> act)
        {
            using var scope = root.CreateScope();
            var repo = scope.ServiceProvider.GetRequiredService<ILoanContractRepository>();
            var loan = (await repo.GetByIdAsync(loanId))!;
            loan.WithBusinessDate(date);
            act(loan);
            await repo.SaveAsync(loan);
        }

        using (var scope = root.CreateScope())
        {
            var repo = scope.ServiceProvider.GetRequiredService<ILoanContractRepository>();
            var loan = LoanContractAggregate.Create(
                Guid.NewGuid(), new Money(10_000m, "CRC"), new InterestRate(12m, RateType.Fixed, 0m, null), 12,
                AmortizationMethod.French, new FrenchAmortizationCalculator(), new Dictionary<string, object>(),
                businessDate: day0);
            loan.Disburse("WIRE", "CR1");
            loan.ConfirmDisbursement("test");
            loanId = loan.Id;
            await repo.SaveAsync(loan);
        }

        var due1 = day0.AddMonths(1);
        var d1 = due1.AddDays(1);
        var d2 = due1.AddDays(7);

        await Do(d1, l => { l.TryAccrueInterest(d1); l.ProcessDelinquency(d1, 5, 36m, 150m, 90); });
        await Do(d2, l => { l.TryAccrueInterest(d2); l.ProcessDelinquency(d2, 5, 36m, 150m, 90); });
        await Do(d2, l => l.ApplyPayment(Guid.NewGuid(), new Money(l.State.Installments.First().TotalPending / 2, "CRC"), PaymentMethod.ACH));
        await Do(d2, l => l.ApplyPayment(Guid.NewGuid(), new Money(l.State.Installments.First().TotalPending, "CRC"), PaymentMethod.ACH));
        var d3 = d2.AddDays(1);
        await Do(d3, l =>
        {
            l.ChangePrepaymentRecalculation(PrepaymentRecalculation.ReduceInstallment);
            l.TryAccrueInterest(d3);
            var cuota = l.State.Installments.First(i => !i.IsPaid).Scheduled;
            l.ApplyPayment(Guid.NewGuid(), new Money(cuota + 3_000m, "CRC"), PaymentMethod.ACH);
        });

        await CatchUpProjectionsAsync(root, db.ConnectionString);

        await using (var c = new NpgsqlConnection(db.ConnectionString))
        {
            (await c.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM projection_failures WHERE resolved = false")).Should().Be(0);
            var row = await c.QuerySingleAsync(
                @"SELECT status, overdue_amount, past_due_since, payments_missed, payments_made, max_days_past_due,
                         last_past_due_at, last_cured_at, prepayment_recalculation, term_months
                  FROM rm_loan_summaries WHERE loan_id = @id", new { id = loanId });
            ((string)row.status).Should().Be("Active", "pagó todo lo vencido");
            ((decimal)row.overdue_amount).Should().Be(0m);
            ((DateTime?)row.past_due_since).Should().BeNull();
            ((int)row.payments_missed).Should().Be(1, "historial");
            ((int)row.payments_made).Should().Be(2);
            ((int)row.max_days_past_due).Should().BeGreaterThanOrEqualTo(7);
            ((DateTime?)row.last_past_due_at).Should().NotBeNull();
            ((DateTime?)row.last_cured_at).Should().NotBeNull();
            ((string)row.prepayment_recalculation).Should().Be("ReduceInstallment");
            ((int)row.term_months).Should().Be(12);
            (await c.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM rm_delinquent_loans WHERE loan_id = @id", new { id = loanId }))
                .Should().Be(0, "ya no está en mora");

            // Cuotas: la 1ª y la 2ª pagadas; con ReduceInstallment se conserva el plazo y baja la cuota restante.
            var inst = (await c.QueryAsync<InstRow>(
                @"SELECT installment_number AS N, status AS Status, scheduled AS Scheduled,
                         late_fee_pending AS LateFeePending, penalty_interest_pending AS PenaltyInterestPending
                  FROM rm_loan_installments WHERE loan_id = @id ORDER BY installment_number",
                new { id = loanId })).ToList();
            inst.Count.Should().Be(12);
            inst.Take(2).Should().OnlyContain(r => r.Status == "Paid");
            inst.Skip(2).Should().OnlyContain(r => r.Status == "Pending");
            inst.Should().OnlyContain(r => r.LateFeePending == 0m && r.PenaltyInterestPending == 0m);
            inst[3].Scheduled.Should().BeLessThan(inst[0].Scheduled, "la cuota bajó tras el abono a capital");
        }

        var maintained = await SnapshotProjectionsAsync(db.ConnectionString);
        await TruncateProjectionsAsync(db.ConnectionString);
        await CatchUpProjectionsAsync(root, db.ConnectionString);
        var rebuilt = await SnapshotProjectionsAsync(db.ConnectionString);

        foreach (var table in maintained.Keys)
            rebuilt[table].Should().Equal(maintained[table], $"{table}: reconstruir debe dar lo mismo que mantener al día");
    }

    /// <summary>
    /// Tarea 6.9: mide cada job con un volumen mayor al real, multiplicando los streams de la copia.
    /// Solo corre con CREDIT_BENCH_COPIES=N (N copias de cada stream); sin la variable no hace nada.
    /// </summary>
    [PostgresFact]
    public async Task Benchmark_JobDurations_WithMultipliedStreams()
    {
        if (!int.TryParse(Environment.GetEnvironmentVariable("CREDIT_BENCH_COPIES"), out var copies) || copies < 1) return;

        await using var db = ScratchCopy.Create();
        await using (var c = new NpgsqlConnection(db.ConnectionString))
        {
            await c.ExecuteAsync(File.ReadAllText(RepoFile("Src/Core/CreditSystem.Infrastructure/Migrations/20261115_RepairStreamVersionDrift.sql")));
            await c.ExecuteAsync("""
                CREATE TEMP TABLE bench_src AS SELECT stream_id, stream_type, version FROM event_streams;
                INSERT INTO event_streams (stream_id, stream_type, version)
                SELECT md5(s.stream_id::text || k)::uuid, s.stream_type, s.version
                FROM bench_src s CROSS JOIN generate_series(1, @Copies) k;
                INSERT INTO stored_events (stream_id, event_type, event_data, metadata, version, hash, previous_hash, occurred_at)
                SELECT md5(e.stream_id::text || k)::uuid, e.event_type,
                       replace(e.event_data::text, e.stream_id::text, md5(e.stream_id::text || k)::uuid::text)::jsonb,
                       e.metadata, e.version, encode(sha256((gen_random_uuid()::text)::bytea), 'hex'), NULL, e.occurred_at
                FROM stored_events e CROSS JOIN generate_series(1, @Copies) k
                WHERE e.stream_id IN (SELECT stream_id FROM bench_src)
                ORDER BY e.sequence;
                """, new { Copies = copies }, commandTimeout: 600);
        }

        long streams, events;
        await using (var c = new NpgsqlConnection(db.ConnectionString))
        {
            streams = await c.ExecuteScalarAsync<long>("SELECT COUNT(*) FROM event_streams");
            events = await c.ExecuteScalarAsync<long>("SELECT COUNT(*) FROM stored_events");
        }
        _output.WriteLine($"BENCH streams={streams} eventos={events}");

        await using var root = Build(db.ConnectionString);
        async Task Time<T>(string name) where T : notnull
        {
            using var scope = root.CreateScope();
            var job = scope.ServiceProvider.GetRequiredService<T>();
            var sw = System.Diagnostics.Stopwatch.StartNew();
            await (Task)typeof(T).GetMethod("ExecuteAsync")!.Invoke(job, new object?[] { default(CancellationToken) })!;
            _output.WriteLine($"BENCH {name}: {sw.Elapsed.TotalSeconds:F1} s");
        }
        await Time<InterestAccrualJob>("InterestAccrualJob");
        await Time<PaymentMissedJob>("PaymentMissedJob");
        await Time<RiskClassificationJob>("RiskClassificationJob");
        await Time<RateAdjustmentJob>("RateAdjustmentJob");
        await Time<RevolvingInterestAccrualJob>("RevolvingInterestAccrualJob");
        await Time<StatementGenerationJob>("StatementGenerationJob");
        await Time<RevolvingPaymentMissedJob>("RevolvingPaymentMissedJob");
    }
}

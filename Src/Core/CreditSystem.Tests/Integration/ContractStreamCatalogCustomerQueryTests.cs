using CreditSystem.Domain.Aggregates.LoanContract;
using CreditSystem.Domain.Enums;
using CreditSystem.Domain.Services.Amortization;
using CreditSystem.Domain.ValueObjects;
using CreditSystem.Infrastructure.EventStore;
using Dapper;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;

namespace CreditSystem.Tests.Integration;

/// <summary>
/// La búsqueda de préstamos de un cliente sale del evento ContractCreated del event store (D-00),
/// escrito por el serializador real, y usa el índice de la migración 20261115.
/// </summary>
[Collection(PostgresCollection.Name)]
public class ContractStreamCatalogCustomerQueryTests
{
    private readonly PostgresIntegrationFixture _db;

    public ContractStreamCatalogCustomerQueryTests(PostgresIntegrationFixture db) => _db = db;

    private static string MigrationSql()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "CreditBackend.sln")))
            dir = dir.Parent;
        dir.Should().NotBeNull("la solución debe encontrarse subiendo desde el directorio de pruebas");
        return File.ReadAllText(Path.Combine(dir!.FullName,
            "Src/Core/CreditSystem.Infrastructure/Migrations/20261115_ContractCreatedCustomerIndex.sql"));
    }

    private async Task<Guid> CreateLoanAsync(Guid customerId)
    {
        var loan = LoanContractAggregate.Create(
            customerId, new Money(10_000m, "USD"), new InterestRate(12m, RateType.Fixed, 0m, null), 12,
            AmortizationMethod.French, new FrenchAmortizationCalculator(), new Dictionary<string, object>());
        var store = new PostgresEventStore(_db.ConnectionString, new JsonEventSerializer(),
            new Sha256HashGenerator(), NullLogger<PostgresEventStore>.Instance);
        await store.AppendAsync(loan.Id, "LoanContract", loan.UncommittedEvents, 0);
        return loan.Id;
    }

    [PostgresFact]
    public async Task FindsOnlyThatCustomersLoanStreams_AndMigrationCreatesIndex()
    {
        await using (var c = await _db.OpenAsync())
            await c.ExecuteAsync(MigrationSql());

        var customer = Guid.NewGuid();
        var mine1 = await CreateLoanAsync(customer);
        var mine2 = await CreateLoanAsync(customer);
        await CreateLoanAsync(Guid.NewGuid());

        var catalog = new PostgresContractStreamCatalog(_db.ConnectionString);
        var found = await catalog.GetLoanStreamIdsByCustomerAsync(customer);

        found.Should().BeEquivalentTo(new[] { mine1, mine2 });
        (await catalog.GetLoanStreamIdsByCustomerAsync(Guid.NewGuid())).Should().BeEmpty();

        await using var check = await _db.OpenAsync();
        (await check.ExecuteScalarAsync<bool>(
            "SELECT EXISTS(SELECT 1 FROM pg_indexes WHERE indexname = 'idx_stored_events_contract_created_customer')"))
            .Should().BeTrue();
    }
}

using CreditSystem.Domain.Abstractions.EventStore;
using CreditSystem.Domain.Aggregates.LoanContract;
using CreditSystem.Domain.Enums;
using CreditSystem.Domain.Services.Amortization;
using CreditSystem.Domain.ValueObjects;
using CreditSystem.Infrastructure.EventStore;
using FluentAssertions;

namespace CreditSystem.Tests.E2E;

/// <summary>
/// E2E (base real): el catálogo enumera desde event_streams sin depender de ninguna proyección rm_*.
/// Los corre el usuario; no se ejecutan en el flujo automático.
/// </summary>
public class ContractStreamCatalogE2ETests : IAsyncLifetime
{
    private readonly E2EFixture _fx = new();
    private readonly List<Guid> _loanIds = new();

    public Task InitializeAsync() => Task.CompletedTask;
    public Task DisposeAsync() => _fx.CleanupAsync(loanIds: _loanIds);

    private async Task<Guid> CreateLoanAsync()
    {
        var aggregate = LoanContractAggregate.Create(
            customerId: Guid.NewGuid(),
            principal: new Money(10_000m, "USD"),
            rate: new InterestRate(12m, RateType.Fixed, 0m, null),
            termMonths: 12,
            amortizationMethod: AmortizationMethod.French,
            calculator: new FrenchAmortizationCalculator(),
            evaluationMetadata: new Dictionary<string, object>());
        await _fx.BuildLoanRepository().SaveAsync(aggregate);
        _loanIds.Add(aggregate.Id);
        return aggregate.Id;
    }

    [Fact]
    public async Task Catalog_IncludesLoanEvenWhenProjectionHasNotRunYet()
    {
        var loanId = await CreateLoanAsync();
        var catalog = new PostgresContractStreamCatalog(E2EFixture.ConnectionString);

        // Nadie ejecutó proyectores: rm_loan_summaries no tiene este préstamo.
        var found = new List<Guid>();
        await foreach (var id in catalog.EnumerateAsync(ContractStreamTypes.LoanContract, pageSize: 50))
            found.Add(id);

        found.Should().Contain(loanId);
    }

    [Fact]
    public async Task Catalog_PaginatesWithoutRepeatsOrOmissions()
    {
        var created = new[] { await CreateLoanAsync(), await CreateLoanAsync(), await CreateLoanAsync() };
        var catalog = new PostgresContractStreamCatalog(E2EFixture.ConnectionString);

        var found = new List<Guid>();
        await foreach (var id in catalog.EnumerateAsync(ContractStreamTypes.LoanContract, pageSize: 2))
            found.Add(id);

        found.Should().OnlyHaveUniqueItems();
        found.Should().Contain(created);
    }

    [Fact]
    public async Task Catalog_DoesNotReturnLoansForRevolvingType()
    {
        var loanId = await CreateLoanAsync();
        var catalog = new PostgresContractStreamCatalog(E2EFixture.ConnectionString);

        var found = new List<Guid>();
        await foreach (var id in catalog.EnumerateAsync(ContractStreamTypes.RevolvingCredit, pageSize: 50))
            found.Add(id);

        found.Should().NotContain(loanId);
    }
}

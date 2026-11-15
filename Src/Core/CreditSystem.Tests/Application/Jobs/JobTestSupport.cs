using CreditSystem.Domain.Abstractions.EventStore;
using CreditSystem.Domain.Aggregates.LoanContract;
using CreditSystem.Domain.Enums;
using CreditSystem.Domain.Services.Amortization;
using CreditSystem.Domain.ValueObjects;
using NSubstitute;

namespace CreditSystem.Tests.Application.Jobs;

internal static class JobTestSupport
{
    /// <summary>Catálogo que devuelve los ids dados en la primera página y vacío después.</summary>
    public static IContractStreamCatalog CatalogReturning(string streamType, params Guid[] ids)
    {
        var catalog = Substitute.For<IContractStreamCatalog>();
        catalog.GetStreamIdsAsync(streamType, Arg.Any<Guid?>(), Arg.Any<int>(), Arg.Any<CancellationToken>())
            .Returns(call => call.ArgAt<Guid?>(1) is null
                ? (IReadOnlyList<Guid>)ids.ToList()
                : Array.Empty<Guid>());
        return catalog;
    }

    public static LoanContractAggregate ActiveLoan(
        decimal principal = 10_000m,
        string currency = "USD",
        InterestRate? rate = null,
        int termMonths = 12)
    {
        var loan = LoanContractAggregate.Create(
            Guid.NewGuid(),
            new Money(principal, currency),
            rate ?? new InterestRate(12m, RateType.Fixed, 0m, null),
            termMonths,
            AmortizationMethod.French,
            new FrenchAmortizationCalculator(),
            new Dictionary<string, object>());
        loan.Disburse("Transfer", "CR1");
        loan.ConfirmDisbursement("test");
        loan.ClearUncommittedEvents();
        return loan;
    }
}

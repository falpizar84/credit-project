using CreditSystem.Domain.Abstractions.Repositories;
using CreditSystem.Domain.Aggregates.LoanContract.Events;
using CreditSystem.Domain.Enums;
using CreditSystem.Infrastructure.Projections;
using CreditSystem.Infrastructure.Projectors;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;

namespace CreditSystem.Tests.Infrastructure.Projectors;

public class LoanSummaryProjectorRiskTests
{
    private readonly IProjectionStore _store = Substitute.For<IProjectionStore>();
    private readonly LoanSummaryProjector _projector;

    public LoanSummaryProjectorRiskTests()
    {
        _projector = new LoanSummaryProjector(
            _store,
            Substitute.For<ICustomerReadRepository>(),
            NullLogger<LoanSummaryProjector>.Instance);
    }

    private static LoanRiskCategoryChanged Event(Guid loanId, LoanRiskCategory category, decimal provision) => new()
    {
        AggregateId = loanId,
        NewCategory = category,
        EstimatedProvision = provision,
        DaysOverdue = 40,
        ClassifiedAt = DateTime.UtcNow,
        Version = 7
    };

    private static T Prop<T>(object parameters, string name) =>
        (T)parameters.GetType().GetProperty(name)!.GetValue(parameters)!;

    [Fact]
    public async Task Projects_CategoryAndProvision_IntoLoanSummary()
    {
        var loanId = Guid.NewGuid();
        string? sql = null;
        object? parameters = null;
        await _store.ExecuteAsync(
            Arg.Do<string>(s => sql = s), Arg.Do<object?>(p => parameters = p), Arg.Any<CancellationToken>());

        await _projector.ProjectAsync(Event(loanId, LoanRiskCategory.B1, 500m));

        sql.Should().Contain("UPDATE rm_loan_summaries").And.Contain("risk_category").And.Contain("estimated_provision");
        Prop<Guid>(parameters!, "LoanId").Should().Be(loanId);
        Prop<string>(parameters!, "Category").Should().Be("B1");
        Prop<decimal>(parameters!, "Provision").Should().Be(500m);
        Prop<int>(parameters!, "Version").Should().Be(7);
    }

    [Fact]
    public async Task Reprocessing_TheSameEvent_SendsTheSameAbsoluteValues()
    {
        var evt = Event(Guid.NewGuid(), LoanRiskCategory.C2, 1234.5m);
        var captured = new List<object?>();
        await _store.ExecuteAsync(
            Arg.Any<string>(), Arg.Do<object?>(p => captured.Add(p)), Arg.Any<CancellationToken>());

        await _projector.ProjectAsync(evt);
        await _projector.ProjectAsync(evt);

        captured.Should().HaveCount(2);
        Prop<string>(captured[0]!, "Category").Should().Be(Prop<string>(captured[1]!, "Category"));
        Prop<decimal>(captured[0]!, "Provision").Should().Be(Prop<decimal>(captured[1]!, "Provision"));
    }
}

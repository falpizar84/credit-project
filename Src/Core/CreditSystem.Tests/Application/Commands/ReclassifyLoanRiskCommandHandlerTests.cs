using CreditSystem.Application.Commands.ReclassifyLoanRisk;
using CreditSystem.Domain.Abstractions;
using CreditSystem.Domain.Aggregates.LoanContract;
using CreditSystem.Domain.Enums;
using CreditSystem.Domain.Services;
using CreditSystem.Domain.Services.Amortization;
using CreditSystem.Domain.ValueObjects;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;

namespace CreditSystem.Tests.Application.Commands;

public class ReclassifyLoanRiskCommandHandlerTests
{
    private readonly ILoanContractRepository _repository = Substitute.For<ILoanContractRepository>();
    private readonly ReclassifyLoanRiskCommandHandler _handler;

    public ReclassifyLoanRiskCommandHandlerTests()
    {
        _handler = new ReclassifyLoanRiskCommandHandler(
            _repository, NullLogger<ReclassifyLoanRiskCommandHandler>.Instance);
    }

    private static LoanContractAggregate ActiveLoan()
    {
        var loan = LoanContractAggregate.Create(
            Guid.NewGuid(), new Money(10_000m, "USD"), new InterestRate(12m, RateType.Fixed, 0m, null),
            12, AmortizationMethod.French, new FrenchAmortizationCalculator(), new Dictionary<string, object>());
        loan.Disburse("Transfer", "CR1");
        loan.ConfirmDisbursement("test");
        loan.ClearUncommittedEvents();
        return loan;
    }

    [Fact]
    public async Task Handle_WhenLoanMissing_ReturnsNotFound_AndDoesNotSave()
    {
        _repository.GetByIdAsync(Arg.Any<Guid>(), Arg.Any<CancellationToken>()).Returns((LoanContractAggregate?)null);

        var result = await _handler.Handle(
            new ReclassifyLoanRiskCommand { LoanId = Guid.NewGuid(), Category = LoanRiskCategory.B1 }, default);

        result.Outcome.Should().Be(ReclassifyLoanRiskOutcome.NotFound);
        await _repository.DidNotReceive().SaveAsync(Arg.Any<LoanContractAggregate>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Handle_Degradation_SavesAggregateWithManualEvent()
    {
        var loan = ActiveLoan();
        _repository.GetByIdAsync(loan.Id, Arg.Any<CancellationToken>()).Returns(loan);

        var result = await _handler.Handle(
            new ReclassifyLoanRiskCommand { LoanId = loan.Id, Category = LoanRiskCategory.C1 }, default);

        result.Outcome.Should().Be(ReclassifyLoanRiskOutcome.Reclassified);
        await _repository.Received(1).SaveAsync(loan, Arg.Any<CancellationToken>());
        loan.State.RiskCategory.Should().Be(LoanRiskCategory.C1);
    }

    [Fact]
    public async Task Handle_Improvement_ReturnsImprovementNotAllowed_AndDoesNotSave()
    {
        var loan = ActiveLoan();
        loan.ReclassifyRiskManually(LoanRiskCategory.C1, DateTime.UtcNow);
        loan.ClearUncommittedEvents();
        _repository.GetByIdAsync(loan.Id, Arg.Any<CancellationToken>()).Returns(loan);

        var result = await _handler.Handle(
            new ReclassifyLoanRiskCommand { LoanId = loan.Id, Category = LoanRiskCategory.A2 }, default);

        result.Outcome.Should().Be(ReclassifyLoanRiskOutcome.ImprovementNotAllowed);
        await _repository.DidNotReceive().SaveAsync(Arg.Any<LoanContractAggregate>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Handle_SameCategory_ReturnsUnchanged_AndDoesNotSave()
    {
        var loan = ActiveLoan();
        loan.ReclassifyRiskManually(LoanRiskCategory.B1, DateTime.UtcNow);
        loan.ClearUncommittedEvents();
        _repository.GetByIdAsync(loan.Id, Arg.Any<CancellationToken>()).Returns(loan);

        var result = await _handler.Handle(
            new ReclassifyLoanRiskCommand { LoanId = loan.Id, Category = LoanRiskCategory.B1 }, default);

        result.Outcome.Should().Be(ReclassifyLoanRiskOutcome.Unchanged);
        result.Success.Should().BeTrue();
        await _repository.DidNotReceive().SaveAsync(Arg.Any<LoanContractAggregate>(), Arg.Any<CancellationToken>());
    }
}

using CreditSystem.Application.Job;
using CreditSystem.Domain.Abstractions;
using CreditSystem.Domain.Abstractions.EventStore;
using CreditSystem.Domain.Abstractions.Repositories;
using CreditSystem.Domain.Aggregates.LoanContract;
using CreditSystem.Domain.Entities;
using CreditSystem.Domain.Enums;
using CreditSystem.Domain.ValueObjects;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;

namespace CreditSystem.Tests.Application.Jobs;

public class RateAdjustmentJobTests
{
    private readonly ILoanContractRepository _repository = Substitute.For<ILoanContractRepository>();
    private readonly IReferenceRateRepository _referenceRateRepository = Substitute.For<IReferenceRateRepository>();
    private readonly FixedTimeProvider _time = new(DateTime.UtcNow);

    private RateAdjustmentJob CreateJob(params Guid[] loanIds) =>
        new(JobTestSupport.CatalogReturning(ContractStreamTypes.LoanContract, loanIds),
            _repository, _referenceRateRepository, _time, NullLogger<RateAdjustmentJob>.Instance);

    private static LoanContractAggregate ActiveVariableLoan() =>
        JobTestSupport.ActiveLoan(
            principal: 10_000m, currency: "CRC", termMonths: 24,
            rate: new InterestRate(12.25m, RateType.Variable, 8.0m, "TBP_CRC"));

    private void ReferenceRateIs(string id, decimal value) =>
        _referenceRateRepository.GetCurrentAsync(id, Arg.Any<CancellationToken>())
            .Returns(new ReferenceRateEntry
            {
                Id = id, Name = "TBP", CurrentValue = value,
                EffectiveDate = DateTime.UtcNow, Source = "BCCR", UpdatedAt = DateTime.UtcNow
            });

    [Fact]
    public async Task ExecuteAsync_WhenRateChanged_CallsSaveAsync()
    {
        var loan = ActiveVariableLoan();
        _repository.GetByIdAsync(loan.Id, Arg.Any<CancellationToken>()).Returns(loan);
        ReferenceRateIs("TBP_CRC", 5.0m);

        await CreateJob(loan.Id).ExecuteAsync();

        await _repository.Received(1).SaveAsync(loan, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task ExecuteAsync_WhenRateUnchanged_DoesNotCallSaveAsync()
    {
        var loan = ActiveVariableLoan(); // 12.25 = 4.25 + 8
        _repository.GetByIdAsync(loan.Id, Arg.Any<CancellationToken>()).Returns(loan);
        ReferenceRateIs("TBP_CRC", 4.25m);

        await CreateJob(loan.Id).ExecuteAsync();

        await _repository.DidNotReceive().SaveAsync(Arg.Any<LoanContractAggregate>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task ExecuteAsync_FixedRateLoan_IsSkippedBeforeConsultingReferenceRates()
    {
        var fixedLoan = JobTestSupport.ActiveLoan();
        _repository.GetByIdAsync(fixedLoan.Id, Arg.Any<CancellationToken>()).Returns(fixedLoan);

        await CreateJob(fixedLoan.Id).ExecuteAsync();

        await _referenceRateRepository.DidNotReceive().GetCurrentAsync(Arg.Any<string>(), Arg.Any<CancellationToken>());
        await _repository.DidNotReceive().SaveAsync(Arg.Any<LoanContractAggregate>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task ExecuteAsync_WhenNoLoans_DoesNothing()
    {
        await CreateJob().ExecuteAsync();

        await _repository.DidNotReceive().GetByIdAsync(Arg.Any<Guid>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task ExecuteAsync_WhenReferenceRateNotFound_SkipsLoan()
    {
        var loan = ActiveVariableLoan();
        _repository.GetByIdAsync(loan.Id, Arg.Any<CancellationToken>()).Returns(loan);
        _referenceRateRepository.GetCurrentAsync("TBP_CRC", Arg.Any<CancellationToken>())
            .Returns((ReferenceRateEntry?)null);

        await CreateJob(loan.Id).ExecuteAsync();

        await _repository.DidNotReceive().SaveAsync(Arg.Any<LoanContractAggregate>(), Arg.Any<CancellationToken>());
    }
}

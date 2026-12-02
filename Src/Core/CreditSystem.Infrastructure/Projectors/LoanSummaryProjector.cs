
using CreditSystem.Domain.Aggregates.LoanContract.Events;
using CreditSystem.Domain.Abstractions.Events;
using CreditSystem.Domain.Abstractions.Repositories;
using CreditSystem.Domain.Enums;
using CreditSystem.Domain.Models.ReadModels;
using CreditSystem.Infrastructure.Projections;
using Microsoft.Extensions.Logging;

namespace CreditSystem.Infrastructure.Projectors;

// Infrastructure/Projectors/LoanSummaryProjector.cs
public class LoanSummaryProjector : IProjection
{
    private readonly IProjectionStore _store;
    private readonly ICustomerReadRepository _customerService;
    private readonly ILogger<LoanSummaryProjector> _logger;

    public string ProjectionName => "LoanSummary";

    public LoanSummaryProjector(
        IProjectionStore store,
        ICustomerReadRepository customerService,
        ILogger<LoanSummaryProjector> logger)
    {
        _store = store;
        _customerService = customerService;
        _logger = logger;
    }

    public async Task ProjectAsync(IDomainEvent @event, CancellationToken ct = default)
    {
        switch (@event)
        {
            case ContractCreated e:
                await HandleContractCreated(e, ct);
                break;
            case LoanDisbursed e:
                await HandleLoanDisbursed(e, ct);
                break;
            case InterestAccrued e:
                await HandleInterestAccrued(e, ct);
                break;
            case PaymentApplied e:
                await HandlePaymentApplied(e, ct);
                break;
            case PaymentMissed e:
                await HandlePaymentMissed(e, ct);
                break;
            case PrepaymentRecalculationChanged e:
                await HandlePrepaymentRecalculationChanged(e, ct);
                break;
            case LateFeeCharged e:
                await HandleLateFeeCharged(e, ct);
                break;
            case PenaltyInterestAccrued e:
                await HandlePenaltyInterestAccrued(e, ct);
                break;
            case ContractDefaulted e:
                await HandleContractDefaulted(e, ct);
                break;
            case ContractPaidOff e:
                await HandleContractPaidOff(e, ct);
                break;
            case ContractRestructured e:
                await HandleContractRestructured(e, ct);
                break;
            case RateAdjusted e:
                await HandleRateAdjusted(e, ct);
                break;
            case DisbursementConfirmed e:
                await HandleDisbursementConfirmed(e, ct);
                break;
            case DisbursementFailed e:
                await HandleDisbursementFailed(e, ct);
                break;
            case LoanRiskCategoryChanged e:
                await HandleLoanRiskCategoryChanged(e, ct);
                break;
        }
    }

    private async Task HandleContractCreated(ContractCreated e, CancellationToken ct)
    {
        var customer = await _customerService.GetByIdAsync(e.CustomerId, ct);
        var firstPayment = e.Schedule?.Entries.FirstOrDefault();

        var model = new LoanSummaryReadModel
        {
            LoanId = e.AggregateId,
            CustomerId = e.CustomerId,
            CustomerName = customer?.FullName,
            Principal = e.Principal?.Amount ?? 0,
            CurrentBalance = e.Principal?.Amount ?? 0,
            AccruedInterest = 0,
            TotalFees = e.OriginationFee?.Amount ?? 0,
            OriginationFee = e.OriginationFee?.Amount ?? 0,
            AccruedPenaltyInterest = 0,
            InterestRate = e.InterestRate?.AnnualRate ?? 0,
            TermMonths = e.TermMonths,
            Status = "Approved",
            PaymentsMade = 0,
            PaymentsMissed = 0,
            NextPaymentDate = firstPayment?.DueDate,
            NextPaymentAmount = firstPayment?.TotalPayment.Amount,
            CreatedAt = e.OccurredAt,
            Version = e.Version,
            UpdatedAt = DateTime.UtcNow,
            RateType = e.RateType.ToString(),
            Spread = e.Spread,
            ReferenceRateId = e.ReferenceRateId,
            PrepaymentRecalculation = (e.PrepaymentRecalculation ?? CreditSystem.Domain.Enums.PrepaymentRecalculation.ReduceTerm).ToString()
        };

        await _store.UpsertAsync("rm_loan_summaries", model, "loan_id", ct);
        
        _logger.LogDebug("Projected ContractCreated for loan {LoanId}", e.AggregateId);
    }

    private async Task HandleLoanDisbursed(LoanDisbursed e, CancellationToken ct)
    {
        const string sql = @"
            UPDATE rm_loan_summaries
            SET status = 'Disbursing',
                disbursed_at = @DisbursedAt,
                version = @Version,
                updated_at = @Now
            WHERE loan_id = @LoanId";

        await _store.ExecuteAsync(sql, new
        {
            LoanId = e.AggregateId,
            DisbursedAt = e.DisbursedAt,
            Version = e.Version,
            Now = DateTime.UtcNow
        }, ct);
    }

    private async Task HandleInterestAccrued(InterestAccrued e, CancellationToken ct)
    {
        const string sql = @"
            UPDATE rm_loan_summaries 
            SET accrued_interest = accrued_interest + @Amount,
                last_interest_accrual_date = @PeriodEnd,
                version = @Version,
                updated_at = @Now
            WHERE loan_id = @LoanId";

        await _store.ExecuteAsync(sql, new
        {
            LoanId = e.AggregateId,
            Amount = e.Amount.Amount,
            PeriodEnd = e.PeriodEnd,
            Version = e.Version,
            Now = DateTime.UtcNow
        }, ct);
    }

    private async Task HandlePaymentApplied(PaymentApplied e, CancellationToken ct)
    {
        // Los eventos nuevos traen el estado y los montos resultantes (StatusAfter, OverdueAmountAfter, ...);
        // los anteriores a installment-level-delinquency pagaban completa la cuota PaymentNumber, así que
        // un pago de esos saca de mora.
        const string sql = @"
            UPDATE rm_loan_summaries
            SET current_balance = @NewBalance,
                accrued_interest = accrued_interest - @InterestPaid,
                accrued_penalty_interest = accrued_penalty_interest - @PenaltyInterestPaid,
                total_fees = total_fees - @FeesPaid,
                payments_made = CASE WHEN @IsNew THEN @PaymentsMadeAfter ELSE @PaymentNumber END,
                term_months = COALESCE(@TermMonthsAfter, term_months),
                last_payment_at = @PaidAt,
                next_payment_date   = CASE WHEN @HasNext THEN @NextPaymentDate   ELSE next_payment_date   END,
                next_payment_amount = CASE WHEN @HasNext THEN @NextPaymentAmount ELSE next_payment_amount END,
                max_days_past_due = GREATEST(max_days_past_due, @DaysPastDue),
                last_cured_at = CASE WHEN status = 'PastDue' AND @NewStatus = 'Active' THEN @PaidAt ELSE last_cured_at END,
                overdue_amount = @OverdueAmount,
                past_due_since = @PastDueSince,
                status = CASE WHEN status IN ('PastDue', 'Active') THEN @NewStatus ELSE status END,
                version = @Version,
                updated_at = @Now
            WHERE loan_id = @LoanId";

        var isNew = e.StatusAfter != null;
        await _store.ExecuteAsync(sql, new
        {
            LoanId = e.AggregateId,
            // Los eventos nuevos siempre llevan BusinessDate y la próxima cuota (nula si ya no quedan);
            // los históricos no la traen y conservan el valor previo.
            HasNext = e.BusinessDate != null,
            NextPaymentDate = e.NextPaymentDueDate,
            NextPaymentAmount = e.NextPaymentAmount,
            NewBalance = e.NewBalance.Amount,
            InterestPaid = e.InterestPaid.Amount,
            PenaltyInterestPaid = e.PenaltyInterestPaid.Amount,
            FeesPaid = e.FeePaid.Amount,
            PaymentNumber = e.PaymentNumber,
            IsNew = isNew,
            PaymentsMadeAfter = e.PaymentsMadeAfter ?? e.PaymentNumber,
            TermMonthsAfter = e.TermMonthsAfter,
            DaysPastDue = e.DaysPastDue ?? 0,
            NewStatus = e.StatusAfter?.ToString() ?? "Active",
            OverdueAmount = e.OverdueAmountAfter ?? 0m,
            PastDueSince = e.PastDueSinceAfter,
            PaidAt = (e.BusinessDate ?? e.OccurredAt), // del evento, no de la hora de proyección: reconstruir da el mismo valor
            Version = e.Version,
            Now = DateTime.UtcNow
        }, ct);
    }

    private async Task HandlePaymentMissed(PaymentMissed e, CancellationToken ct)
    {
        const string sql = @"
            UPDATE rm_loan_summaries
            SET payments_missed = payments_missed + 1,
                total_fees = total_fees + @LateFee,
                accrued_penalty_interest = accrued_penalty_interest + @PenaltyInterestAccrued,
                status = 'PastDue',
                overdue_amount = @OverdueAmount,
                past_due_since = @PastDueSince,
                max_days_past_due = GREATEST(max_days_past_due, @DaysOverdue),
                last_past_due_at = @MissedAt,
                version = @Version,
                updated_at = @Now
            WHERE loan_id = @LoanId";

        await _store.ExecuteAsync(sql, new
        {
            LoanId = e.AggregateId,
            LateFee = e.LateFeeApplied.Amount,
            PenaltyInterestAccrued = e.PenaltyInterestAccrued.Amount,
            // Evento histórico: la cuota y sus cargos eran lo vencido.
            OverdueAmount = e.OverdueAmountAfter ?? (e.AmountDue.Amount + e.LateFeeApplied.Amount + e.PenaltyInterestAccrued.Amount),
            PastDueSince = e.PastDueSinceAfter ?? e.DueDate,
            DaysOverdue = e.DaysOverdue,
            MissedAt = (e.BusinessDate ?? e.OccurredAt),
            Version = e.Version,
            Now = DateTime.UtcNow
        }, ct);
    }

    private async Task HandlePrepaymentRecalculationChanged(PrepaymentRecalculationChanged e, CancellationToken ct)
    {
        const string sql = @"
            UPDATE rm_loan_summaries
            SET prepayment_recalculation = @Mode,
                version = @Version,
                updated_at = @Now
            WHERE loan_id = @LoanId";

        await _store.ExecuteAsync(sql, new
        {
            LoanId = e.AggregateId,
            Mode = e.New.ToString(),
            Version = e.Version,
            Now = DateTime.UtcNow
        }, ct);
    }

    private async Task HandleLateFeeCharged(LateFeeCharged e, CancellationToken ct)
    {
        const string sql = @"
            UPDATE rm_loan_summaries
            SET total_fees = total_fees + @Amount,
                overdue_amount = @OverdueAmount,
                past_due_since = @PastDueSince,
                version = @Version,
                updated_at = @Now
            WHERE loan_id = @LoanId";

        await _store.ExecuteAsync(sql, new
        {
            LoanId = e.AggregateId,
            Amount = e.Amount.Amount,
            OverdueAmount = e.OverdueAmountAfter ?? 0m,
            PastDueSince = e.PastDueSinceAfter,
            Version = e.Version,
            Now = DateTime.UtcNow
        }, ct);
    }

    private async Task HandlePenaltyInterestAccrued(PenaltyInterestAccrued e, CancellationToken ct)
    {
        const string sql = @"
            UPDATE rm_loan_summaries
            SET accrued_penalty_interest = accrued_penalty_interest + @Amount,
                overdue_amount = @OverdueAmount,
                past_due_since = @PastDueSince,
                version = @Version,
                updated_at = @Now
            WHERE loan_id = @LoanId";

        await _store.ExecuteAsync(sql, new
        {
            LoanId = e.AggregateId,
            Amount = e.Amount.Amount,
            OverdueAmount = e.OverdueAmountAfter ?? 0m,
            PastDueSince = e.PastDueSinceAfter,
            Version = e.Version,
            Now = DateTime.UtcNow
        }, ct);
    }

    private async Task HandleContractDefaulted(ContractDefaulted e, CancellationToken ct)
    {
        const string sql = @"
        UPDATE rm_loan_summaries 
        SET status = 'Default',
            defaulted_at = @DefaultedAt,
            version = @Version,
            updated_at = @Now
        WHERE loan_id = @LoanId";

        await _store.ExecuteAsync(sql, new
        {
            LoanId = e.AggregateId,
            DefaultedAt = (e.BusinessDate ?? e.OccurredAt),
            Version = e.Version,
            Now = DateTime.UtcNow
        }, ct);

        _logger.LogDebug("Projected ContractDefaulted for loan {LoanId}", e.AggregateId);
    }

    private async Task HandleContractPaidOff(ContractPaidOff e, CancellationToken ct)
    {
        const string sql = @"
        UPDATE rm_loan_summaries 
        SET status = 'PaidOff',
            current_balance = 0,
            accrued_interest = 0,
            total_fees = 0,
            paid_off_at = @PaidOffAt,
            version = @Version,
            updated_at = @Now
        WHERE loan_id = @LoanId";

        await _store.ExecuteAsync(sql, new
        {
            LoanId = e.AggregateId,
            PaidOffAt = e.PaidOffAt,
            Version = e.Version,
            Now = DateTime.UtcNow
        }, ct);

        _logger.LogDebug("Projected ContractPaidOff for loan {LoanId}", e.AggregateId);
    }

    private async Task HandleContractRestructured(ContractRestructured e, CancellationToken ct)
    {
        var firstPayment = e.NewSchedule.Entries.FirstOrDefault();

        const string sql = @"
        UPDATE rm_loan_summaries 
        SET status = 'Active',
            interest_rate = @NewRate,
            term_months = @NewTermMonths,
            current_balance = current_balance - @ForgiveAmount,
            payments_missed = 0,
            overdue_amount = 0,
            past_due_since = NULL,
            next_payment_date = @NextPaymentDate,
            next_payment_amount = @NextPaymentAmount,
            version = @Version,
            updated_at = @Now
        WHERE loan_id = @LoanId";

        await _store.ExecuteAsync(sql, new
        {
            LoanId = e.AggregateId,
            NewRate = e.NewRate.AnnualRate,
            NewTermMonths = e.NewTermMonths,
            ForgiveAmount = e.ForgiveAmount.Amount,
            NextPaymentDate = firstPayment?.DueDate,
            NextPaymentAmount = firstPayment?.TotalPayment.Amount,
            Version = e.Version,
            Now = DateTime.UtcNow
        }, ct);

        _logger.LogDebug("Projected ContractRestructured for loan {LoanId}", e.AggregateId);
    }

    private async Task HandleLoanRiskCategoryChanged(LoanRiskCategoryChanged e, CancellationToken ct)
    {
        // Valores absolutos tomados del evento: reprocesar el mismo evento deja el mismo resultado.
        const string sql = @"
        UPDATE rm_loan_summaries
        SET risk_category       = @Category,
            estimated_provision = @Provision,
            version             = @Version,
            updated_at          = @Now
        WHERE loan_id = @LoanId";

        await _store.ExecuteAsync(sql, new
        {
            LoanId = e.AggregateId,
            Category = e.NewCategory.ToString(),
            Provision = e.EstimatedProvision,
            Version = e.Version,
            Now = DateTime.UtcNow
        }, ct);

        _logger.LogDebug("Projected LoanRiskCategoryChanged for loan {LoanId}: {Previous} → {New}",
            e.AggregateId, e.PreviousCategory?.ToString() ?? "none", e.NewCategory);
    }

    private async Task HandleRateAdjusted(RateAdjusted e, CancellationToken ct)
    {
        var firstPayment = e.NewSchedule.Entries.FirstOrDefault();

        const string sql = @"
        UPDATE rm_loan_summaries
        SET interest_rate     = @NewRate,
            rate_type         = 'Variable',
            spread            = @Spread,
            reference_rate_id = @ReferenceRateId,
            next_payment_date   = @NextPaymentDate,
            next_payment_amount = @NextPaymentAmount,
            version           = @Version,
            updated_at        = @Now
        WHERE loan_id = @LoanId";

        await _store.ExecuteAsync(sql, new
        {
            LoanId = e.AggregateId,
            NewRate = e.NewRate,
            Spread = e.Spread,
            ReferenceRateId = e.ReferenceRateId,
            NextPaymentDate = firstPayment?.DueDate,
            NextPaymentAmount = firstPayment?.TotalPayment.Amount,
            Version = e.Version,
            Now = DateTime.UtcNow
        }, ct);

        _logger.LogDebug("Projected RateAdjusted for loan {LoanId}: {OldRate}% → {NewRate}%",
            e.AggregateId, e.OldRate, e.NewRate);
    }

    private async Task HandleDisbursementConfirmed(DisbursementConfirmed e, CancellationToken ct)
    {
        const string sql = @"
            UPDATE rm_loan_summaries
            SET status = 'Active',
                version = @Version,
                updated_at = @Now
            WHERE loan_id = @LoanId";

        await _store.ExecuteAsync(sql, new
        {
            LoanId = e.AggregateId,
            Version = e.Version,
            Now = DateTime.UtcNow
        }, ct);
    }

    private async Task HandleDisbursementFailed(DisbursementFailed e, CancellationToken ct)
    {
        const string sql = @"
            UPDATE rm_loan_summaries
            SET status = 'Approved',
                disbursed_at = NULL,
                version = @Version,
                updated_at = @Now
            WHERE loan_id = @LoanId";

        await _store.ExecuteAsync(sql, new
        {
            LoanId = e.AggregateId,
            Version = e.Version,
            Now = DateTime.UtcNow
        }, ct);
    }

    public async Task RebuildAsync(IAsyncEnumerable<IDomainEvent> events, CancellationToken ct = default)
    {
        // Limpiar tabla
        await _store.ExecuteAsync("TRUNCATE TABLE rm_loan_summaries", ct: ct);

        await foreach (var @event in events.WithCancellation(ct))
        {
            await ProjectAsync(@event, ct);
        }
    }
}
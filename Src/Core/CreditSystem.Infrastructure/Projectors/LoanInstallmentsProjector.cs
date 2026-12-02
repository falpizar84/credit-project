using CreditSystem.Domain.Abstractions.Events;
using CreditSystem.Domain.Aggregates.LoanContract;
using CreditSystem.Domain.Aggregates.LoanContract.Events;
using CreditSystem.Domain.Enums;
using CreditSystem.Infrastructure.Projections;

namespace CreditSystem.Infrastructure.Projectors;

/// <summary>
/// Una fila por cuota del plan (<c>rm_loan_installments</c>), con su estado y montos. Aplica las mismas
/// transformaciones que el aggregate (<see cref="InstallmentLedger"/>) a partir de los eventos, así que reconstruir
/// da el mismo resultado.
/// </summary>
public class LoanInstallmentsProjector : IProjection
{
    private readonly IProjectionStore _store;

    public string ProjectionName => "LoanInstallments";

    public LoanInstallmentsProjector(IProjectionStore store) => _store = store;

    public async Task ProjectAsync(IDomainEvent @event, CancellationToken ct = default)
    {
        if (@event is not (ContractCreated or ContractRestructured or RateAdjusted or PaymentMissed
            or LateFeeCharged or PenaltyInterestAccrued or PaymentApplied))
            return;

        var loanId = @event.AggregateId;
        var current = await LoadAsync(loanId, ct);
        var updated = InstallmentLedger.Apply(current, @event);
        await SaveAsync(loanId, updated, ct);
    }

    public async Task RebuildAsync(IAsyncEnumerable<IDomainEvent> events, CancellationToken ct = default)
    {
        await _store.ExecuteAsync("TRUNCATE TABLE rm_loan_installments", ct: ct);
        await foreach (var @event in events.WithCancellation(ct))
            await ProjectAsync(@event, ct);
    }

    private sealed class Row
    {
        public int Number { get; set; }
        public DateTime DueDate { get; set; }
        public string Status { get; set; } = "Pending";
        public decimal Scheduled { get; set; }
        public decimal PlanInterest { get; set; }
        public decimal PlanPrincipal { get; set; }
        public decimal InterestPaid { get; set; }
        public decimal PrincipalPaid { get; set; }
        public decimal InterestDue { get; set; }
        public decimal PrincipalDue { get; set; }
        public decimal LateFeePending { get; set; }
        public decimal PenaltyInterestPending { get; set; }
        public bool LateFeeCharged { get; set; }
        public DateTime? PenaltyAccruedThrough { get; set; }
    }

    private async Task<IReadOnlyList<InstallmentState>> LoadAsync(Guid loanId, CancellationToken ct)
    {
        const string sql = @"
            SELECT installment_number AS Number, due_date AS DueDate, status AS Status, scheduled AS Scheduled,
                   plan_interest AS PlanInterest, plan_principal AS PlanPrincipal,
                   interest_paid AS InterestPaid, principal_paid AS PrincipalPaid,
                   interest_due AS InterestDue, principal_due AS PrincipalDue,
                   late_fee_pending AS LateFeePending, penalty_interest_pending AS PenaltyInterestPending,
                   late_fee_charged AS LateFeeCharged, penalty_accrued_through AS PenaltyAccruedThrough
            FROM rm_loan_installments
            WHERE loan_id = @LoanId
            ORDER BY installment_number";

        var rows = await _store.QueryAsync<Row>(sql, new { LoanId = loanId }, ct);
        return rows.Select(r => new InstallmentState
        {
            Number = r.Number,
            DueDate = r.DueDate,
            Status = Enum.Parse<InstallmentStatus>(r.Status),
            Scheduled = r.Scheduled,
            PlanInterest = r.PlanInterest,
            PlanPrincipal = r.PlanPrincipal,
            InterestPaid = r.InterestPaid,
            PrincipalPaid = r.PrincipalPaid,
            InterestDue = r.InterestDue,
            PrincipalDue = r.PrincipalDue,
            LateFeePending = r.LateFeePending,
            PenaltyInterestPending = r.PenaltyInterestPending,
            LateFeeCharged = r.LateFeeCharged,
            PenaltyAccruedThrough = r.PenaltyAccruedThrough
        }).ToList().AsReadOnly();
    }

    private async Task SaveAsync(Guid loanId, IReadOnlyList<InstallmentState> installments, CancellationToken ct)
    {
        // Las cuotas que ya no existen (recalculo que reduce el plazo) se eliminan; el resto se inserta o actualiza.
        await _store.ExecuteAsync(
            "DELETE FROM rm_loan_installments WHERE loan_id = @LoanId AND NOT (installment_number = ANY(@Numbers))",
            new { LoanId = loanId, Numbers = installments.Select(i => i.Number).ToArray() }, ct);

        const string upsert = @"
            INSERT INTO rm_loan_installments
                (loan_id, installment_number, due_date, status, scheduled, plan_interest, plan_principal,
                 interest_paid, principal_paid, interest_due, principal_due,
                 late_fee_pending, penalty_interest_pending, late_fee_charged, penalty_accrued_through, updated_at)
            VALUES
                (@LoanId, @Number, @DueDate, @Status, @Scheduled, @PlanInterest, @PlanPrincipal,
                 @InterestPaid, @PrincipalPaid, @InterestDue, @PrincipalDue,
                 @LateFeePending, @PenaltyInterestPending, @LateFeeCharged, @PenaltyAccruedThrough, @Now)
            ON CONFLICT (loan_id, installment_number) DO UPDATE SET
                due_date = EXCLUDED.due_date, status = EXCLUDED.status, scheduled = EXCLUDED.scheduled,
                plan_interest = EXCLUDED.plan_interest, plan_principal = EXCLUDED.plan_principal,
                interest_paid = EXCLUDED.interest_paid, principal_paid = EXCLUDED.principal_paid,
                interest_due = EXCLUDED.interest_due, principal_due = EXCLUDED.principal_due,
                late_fee_pending = EXCLUDED.late_fee_pending, penalty_interest_pending = EXCLUDED.penalty_interest_pending,
                late_fee_charged = EXCLUDED.late_fee_charged, penalty_accrued_through = EXCLUDED.penalty_accrued_through,
                updated_at = EXCLUDED.updated_at";

        foreach (var i in installments)
        {
            await _store.ExecuteAsync(upsert, new
            {
                LoanId = loanId,
                i.Number,
                i.DueDate,
                Status = i.Status.ToString(),
                i.Scheduled,
                i.PlanInterest,
                i.PlanPrincipal,
                i.InterestPaid,
                i.PrincipalPaid,
                i.InterestDue,
                i.PrincipalDue,
                i.LateFeePending,
                i.PenaltyInterestPending,
                i.LateFeeCharged,
                i.PenaltyAccruedThrough,
                Now = DateTime.UtcNow
            }, ct);
        }
    }
}

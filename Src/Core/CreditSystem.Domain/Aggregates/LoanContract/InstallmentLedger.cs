using CreditSystem.Domain.Abstractions.Events;
using CreditSystem.Domain.Aggregates.LoanContract.Events;
using CreditSystem.Domain.Enums;
using CreditSystem.Domain.ValueObjects;

namespace CreditSystem.Domain.Aggregates.LoanContract;

/// <summary>
/// Transformaciones puras del estado por cuota a partir de los eventos del préstamo. Las usan el aggregate (para
/// decidir) y los proyectores (para mantener <c>rm_loan_installments</c>), de modo que ambos aplican la misma regla.
/// </summary>
public static class InstallmentLedger
{
    private const decimal Tolerance = 0.005m;

    public static IReadOnlyList<InstallmentState> Build(PaymentSchedule? schedule, int paidCount) =>
        schedule is null
            ? Array.Empty<InstallmentState>()
            : schedule.Entries.Select(x => new InstallmentState
            {
                Number = x.PaymentNumber,
                DueDate = x.DueDate,
                Scheduled = x.TotalPayment.Amount,
                PlanInterest = x.Interest.Amount,
                PlanPrincipal = x.Principal.Amount,
                Status = x.PaymentNumber <= paidCount ? InstallmentStatus.Paid : InstallmentStatus.Pending,
                InterestPaid = x.PaymentNumber <= paidCount ? x.Interest.Amount : 0m,
                PrincipalPaid = x.PaymentNumber <= paidCount ? x.Principal.Amount : 0m
            }).ToList().AsReadOnly();

    public static IReadOnlyList<InstallmentState> Update(
        IReadOnlyList<InstallmentState> list, int number, Func<InstallmentState, InstallmentState> update) =>
        list.Select(i => i.Number == number ? update(i) : i).ToList().AsReadOnly();

    /// <summary>Estado de las cuotas tras un evento de préstamo (sin cambios si el evento no las afecta).</summary>
    public static IReadOnlyList<InstallmentState> Apply(IReadOnlyList<InstallmentState> list, IDomainEvent e) => e switch
    {
        ContractCreated c => Build(c.Schedule, 0),
        ContractRestructured r => Build(r.NewSchedule, 0),
        RateAdjusted a => Build(a.NewSchedule, 0),
        PaymentMissed m => OnPaymentMissed(list, m),
        LateFeeCharged f => OnLateFee(list, f),
        PenaltyInterestAccrued p => OnPenalty(list, p),
        PaymentApplied pay => OnPaymentApplied(list, pay),
        _ => list
    };

    public static IReadOnlyList<InstallmentState> OnPaymentMissed(IReadOnlyList<InstallmentState> list, PaymentMissed e) =>
        Update(list, e.PaymentNumber, i => i with
        {
            Status = InstallmentStatus.PastDue,
            InterestDue = e.InterestDue ?? i.PlanInterest,
            PrincipalDue = e.PrincipalDue ?? i.PlanPrincipal,
            LateFeePending = i.LateFeePending + e.LateFeeApplied.Amount,
            PenaltyInterestPending = i.PenaltyInterestPending + e.PenaltyInterestAccrued.Amount
        });

    public static IReadOnlyList<InstallmentState> OnLateFee(IReadOnlyList<InstallmentState> list, LateFeeCharged e) =>
        Update(list, e.PaymentNumber, i => i with
        {
            LateFeePending = i.LateFeePending + e.Amount.Amount,
            LateFeeCharged = true
        });

    public static IReadOnlyList<InstallmentState> OnPenalty(IReadOnlyList<InstallmentState> list, PenaltyInterestAccrued e) =>
        Update(list, e.PaymentNumber, i => i with
        {
            PenaltyInterestPending = i.PenaltyInterestPending + e.Amount.Amount,
            PenaltyAccruedThrough = e.PeriodEnd
        });

    public static IReadOnlyList<InstallmentState> OnPaymentApplied(IReadOnlyList<InstallmentState> list, PaymentApplied e)
    {
        IReadOnlyList<InstallmentState> installments;
        if (e.Allocations is null)
        {
            // Evento anterior a installment-level-delinquency: el pago cubría completa la cuota PaymentNumber.
            installments = Update(list, e.PaymentNumber, i => i with
            {
                Status = InstallmentStatus.Paid,
                LateFeePending = 0m,
                PenaltyInterestPending = 0m
            });
        }
        else
        {
            installments = list.Select(i =>
            {
                var a = e.Allocations.FirstOrDefault(x => x.Number == i.Number);
                if (a is null) return i;

                var updated = i with
                {
                    InterestPaid = i.InterestPaid + a.Interest,
                    PrincipalPaid = i.PrincipalPaid + a.Principal,
                    LateFeePending = Math.Max(0m, i.LateFeePending - a.LateFee),
                    PenaltyInterestPending = Math.Max(0m, i.PenaltyInterestPending - a.PenaltyInterest)
                };

                var covered = updated.IsPastDue
                    ? updated.RegularPending <= Tolerance && updated.ChargesPending <= Tolerance
                    : updated.InterestPaid + updated.PrincipalPaid >= updated.Scheduled - Tolerance;

                var status = covered ? InstallmentStatus.Paid
                    : updated.IsPastDue ? InstallmentStatus.PastDue
                    : updated.InterestPaid + updated.PrincipalPaid > 0m ? InstallmentStatus.Partial
                    : InstallmentStatus.Pending;

                return updated with { Status = status };
            }).ToList().AsReadOnly();
        }

        if (e.RecalculatedEntries is { Count: > 0 } recalculated)
        {
            var first = recalculated.Min(x => x.PaymentNumber);
            var byNumber = recalculated.ToDictionary(x => x.PaymentNumber);
            installments = installments
                .Where(i => i.Number < first || i.Status != InstallmentStatus.Pending || byNumber.ContainsKey(i.Number))
                .Select(i => byNumber.TryGetValue(i.Number, out var entry)
                    ? i with
                    {
                        Scheduled = entry.TotalPayment.Amount,
                        PlanInterest = entry.Interest.Amount,
                        PlanPrincipal = entry.Principal.Amount
                    }
                    : i)
                .ToList().AsReadOnly();
        }

        return installments;
    }
}

using CreditSystem.Domain.Aggregates.LoanContract.Events;
using CreditSystem.Domain.Abstractions.Events;
using CreditSystem.Domain.Enums;
using CreditSystem.Domain.Exceptions;
using CreditSystem.Domain.Services;
using CreditSystem.Domain.Services.Amortization;
using CreditSystem.Domain.ValueObjects;
using PaymentWaterfall = CreditSystem.Domain.ValueObjects.PaymentWaterfall;

namespace CreditSystem.Domain.Aggregates.LoanContract;

public class LoanContractAggregate
{
    private readonly List<IDomainEvent> _uncommittedEvents = new();
    
    public Guid Id { get; private set; }
    public LoanContractState State { get; private set; }
    public IReadOnlyList<IDomainEvent> UncommittedEvents => _uncommittedEvents.AsReadOnly();

    private DateTime? _businessDate;

    /// <summary>
    /// Fecha contable con la que opera el aggregate (D-08). Los repositorios la fijan al cargar. El respaldo al reloj
    /// real solo existe para aggregates construidos a mano (pruebas); el código de aplicación no depende de él.
    /// </summary>
    public DateTime BusinessDate => _businessDate ?? DateTime.UtcNow;

    /// <summary>Fija la fecha contable de las próximas operaciones (se usa solo la parte de fecha).</summary>
    public LoanContractAggregate WithBusinessDate(DateTime businessDate)
    {
        _businessDate = DateTime.SpecifyKind(businessDate.Date, DateTimeKind.Utc);
        return this;
    }

    // Private constructor for factory method
    private LoanContractAggregate()
    {
        State = LoanContractState.Initial;
    }

    #region Factory Methods

    public static LoanContractAggregate Create(
        Guid customerId,
        Money principal,
        InterestRate rate,
        int termMonths,
        AmortizationMethod amortizationMethod,
        IAmortizationCalculator calculator,
        Dictionary<string, object> evaluationMetadata,
        Money? originationFee = null,
        Guid? productId = null,
        DateTime? businessDate = null,
        PrepaymentRecalculation? prepaymentRecalculation = null)
    {
        var aggregate = new LoanContractAggregate();
        if (businessDate.HasValue) aggregate.WithBusinessDate(businessDate.Value);
        var id = Guid.NewGuid();

        aggregate.Id = id;

        var schedule = calculator.Calculate(principal, rate, termMonths, aggregate.BusinessDate);
        var fee = originationFee ?? Money.Zero(principal.Currency);

        aggregate.Apply(new ContractCreated
        {
            AggregateId = id,
            CustomerId = customerId,
            ProductId = productId,
            Principal = principal,
            InterestRate = rate,
            TermMonths = termMonths,
            AmortizationMethod = amortizationMethod,
            Schedule = schedule,
            OriginationFee = fee,
            EvaluationMetadata = evaluationMetadata,
            RateType = rate.RateType,
            Spread = rate.Spread,
            ReferenceRateId = rate.ReferenceRateId,
            PrepaymentRecalculation = prepaymentRecalculation
        }, isNew: true);

        aggregate.Apply(new ContractApproved
        {
            AggregateId = id,
            CustomerId = customerId,
            ApprovedRate = rate,
            ApprovedPrincipal = principal,
            EvaluationMetadata = evaluationMetadata
        }, isNew: true);

        return aggregate;
    }

    #endregion

    #region Commands

    public void Disburse(string method, string destinationAccount)
    {
        EnsureStatus(ContractStatus.Approved, "Cannot disburse");

        Apply(new LoanDisbursed
        {
            AggregateId = Id,
            Amount = State.Principal,
            DisbursementMethod = method,
            DestinationAccount = destinationAccount,
            DisbursedAt = BusinessDate
        }, isNew: true);
    }

    public void ConfirmDisbursement(string confirmedBy)
    {
        EnsureStatus(ContractStatus.Disbursing, "Cannot confirm disbursement");

        Apply(new DisbursementConfirmed
        {
            AggregateId = Id,
            ConfirmedBy = confirmedBy,
            DisbursedAt = BusinessDate
        }, isNew: true);
    }

    public void FailDisbursement(string reason)
    {
        EnsureStatus(ContractStatus.Disbursing, "Cannot fail disbursement");

        Apply(new DisbursementFailed
        {
            AggregateId = Id,
            Reason = reason,
            FailedAt = BusinessDate
        }, isNew: true);
    }

    public void AccrueInterest(DateTime periodStart, DateTime periodEnd)
    {
        if (State.Status is not (ContractStatus.Active or ContractStatus.PastDue))
            throw new DomainException($"Cannot accrue interest: expected Active or PastDue, got {State.Status}");

        var interest = State.InterestRate.CalculateDailyInterest(State.CurrentBalance);
        var days = (periodEnd - periodStart).Days;
        var totalInterest = new Money(interest.Amount * days, interest.Currency);

        Apply(new InterestAccrued
        {
            AggregateId = Id,
            Amount = totalInterest,
            PeriodStart = periodStart,
            PeriodEnd = periodEnd,
            PrincipalBalance = State.CurrentBalance,
            RateApplied = State.InterestRate
        }, isNew: true);
    }

    public void ApplyPayment(
        Guid paymentId,
        Money amount,
        PaymentMethod method,
        PaymentWaterfall? waterfall = null,
        Money? socialCapitalContributed = null,
        SocialCapitalCollectionMode collectionMode = SocialCapitalCollectionMode.SeparateCollection)
    {
        if (State.Status != ContractStatus.Active && State.Status != ContractStatus.PastDue)
            throw new DomainException("Contract not in payable status");

        if (amount.Currency != State.Principal.Currency)
            throw new DomainException($"Currency mismatch: expected {State.Principal.Currency}, got {amount.Currency}");

        var effectiveWaterfall = waterfall ?? PaymentWaterfall.Default;
        var socialCapital = socialCapitalContributed ?? Money.Zero(amount.Currency);
        var currency = amount.Currency;

        // If social capital is included in the payment, deduct it first so the loan gets the remainder.
        var amountForLoan = collectionMode == SocialCapitalCollectionMode.IncludedInPayment && socialCapital.Amount > 0
            ? new Money(Math.Max(0m, amount.Amount - socialCapital.Amount), currency)
            : amount;

        var remaining = amountForLoan.Amount;
        var allocations = new List<InstallmentAllocation>();
        decimal feePaid = 0m, penaltyPaid = 0m, interestPaid = 0m, principalPaid = 0m;

        // 0) Comisiones que no pertenecen a una cuota (p. ej. formalización): primero, como en la prelación por defecto.
        var generalFees = Math.Max(0m, State.TotalFees.Amount - State.Installments.Sum(i => i.LateFeePending));
        var generalFeePaid = Math.Min(remaining, generalFees);
        remaining -= generalFeePaid;
        feePaid += generalFeePaid;

        // 1) Cuotas vencidas, de la más antigua; 2) la cuota en curso. Dentro de cada una rige la prelación del producto.
        var unfrozenInterest = UnfrozenInterest(State);
        var current = State.Installments
            .Where(i => i.Status is InstallmentStatus.Pending or InstallmentStatus.Partial)
            .OrderBy(i => i.Number).FirstOrDefault();
        var order = State.Installments.Where(i => i.IsPastDue).OrderBy(i => i.Number).ToList();
        if (current is not null) order.Add(current);

        foreach (var inst in order)
        {
            if (remaining <= 0m) break;

            LoanPaymentContext ctx;
            if (inst.IsPastDue)
            {
                ctx = new LoanPaymentContext(
                    TotalFees: new Money(inst.LateFeePending, currency),
                    PenaltyInterest: new Money(inst.PenaltyInterestPending, currency),
                    AccruedInterest: new Money(inst.InterestPending, currency),
                    Principal: new Money(inst.PrincipalPending, currency),
                    Currency: currency);
            }
            else
            {
                var regular = inst.RegularPending;
                var interestPortion = Math.Min(unfrozenInterest, regular);
                ctx = new LoanPaymentContext(
                    TotalFees: Money.Zero(currency),
                    PenaltyInterest: Money.Zero(currency),
                    AccruedInterest: new Money(interestPortion, currency),
                    Principal: new Money(regular - interestPortion, currency),
                    Currency: currency);
            }

            var dist = effectiveWaterfall.Apply(new Money(remaining, currency), ctx);
            var paid = dist.FeesPaid.Amount + dist.PenaltyInterestPaid.Amount + dist.InterestPaid.Amount + dist.PrincipalPaid.Amount;
            if (paid <= 0m) continue;

            remaining -= paid;
            feePaid += dist.FeesPaid.Amount;
            penaltyPaid += dist.PenaltyInterestPaid.Amount;
            interestPaid += dist.InterestPaid.Amount;
            principalPaid += dist.PrincipalPaid.Amount;
            if (!inst.IsPastDue) unfrozenInterest -= dist.InterestPaid.Amount;

            allocations.Add(new InstallmentAllocation(
                inst.Number, dist.FeesPaid.Amount, dist.PenaltyInterestPaid.Amount,
                dist.InterestPaid.Amount, dist.PrincipalPaid.Amount));
        }

        // 3) Lo que sobra después de cubrir lo exigible reduce el capital (primera fase; el adelanto de cuotas es posterior).
        var excess = Math.Max(0m, Math.Min(remaining, State.CurrentBalance.Amount - principalPaid));
        principalPaid += excess;

        var newBalance = new Money(Math.Max(0m, State.CurrentBalance.Amount - principalPaid), currency);

        var tentative = new PaymentApplied
        {
            AggregateId = Id,
            PaymentId = paymentId,
            TotalAmount = amount,
            PrincipalPaid = new Money(principalPaid, currency),
            InterestPaid = new Money(interestPaid, currency),
            PenaltyInterestPaid = new Money(penaltyPaid, currency),
            FeePaid = new Money(feePaid, currency),
            NewBalance = newBalance,
            PaymentNumber = allocations.Count > 0 ? allocations[0].Number : State.PaymentsMade + 1,
            Method = method,
            SocialCapitalContributed = socialCapital,
            Allocations = allocations,
            ExcessToPrincipal = excess,
            DaysPastDue = DaysPastDue(BusinessDate)
        };

        // Si el pago abonó a capital más allá de lo exigible, las cuotas futuras se recalculan en este mismo pago.
        if (excess > 0m && newBalance.Amount > 0m && current is not null)
        {
            var future = State.Installments
                .Where(i => i.Number > current.Number && i.Status == InstallmentStatus.Pending)
                .OrderBy(i => i.Number).ToList();
            if (future.Count > 0)
            {
                var entries = RecalculateFuture(future, newBalance);
                var kept = State.Schedule.Entries.Count(x => x.PaymentNumber < future[0].Number);
                tentative = tentative with
                {
                    RecalculatedEntries = entries,
                    TermMonthsAfter = kept + entries.Count
                };
            }
        }

        // La próxima cuota exigible se calcula sobre el estado resultante (función pura, sin efectos).
        var after = ApplyEvent(State, tentative with { BusinessDate = BusinessDate.Date });
        var next = after.Installments.Where(i => !i.IsPaid).OrderBy(i => i.Number).FirstOrDefault();

        var (overdue, since) = Arrears(after);
        Apply(tentative with
        {
            NextPaymentDueDate = next?.DueDate,
            NextPaymentAmount = next?.TotalPending,
            OverdueAmountAfter = overdue,
            PastDueSinceAfter = since,
            StatusAfter = after.Status,
            PaymentsMadeAfter = after.PaymentsMade,
            // tentative ya trae RecalculatedEntries y TermMonthsAfter
        }, isNew: true);

        if (newBalance.Amount == 0)
        {
            Apply(new ContractPaidOff
            {
                AggregateId = Id,
                FinalPayment = amount,
                TotalPrincipalPaid = State.Principal,
                TotalInterestPaid = State.AccruedInterest + new Money(interestPaid, currency),
                TotalFeesPaid = State.TotalFees,
                PaidOffAt = BusinessDate,
                EarlyPayoff = State.PaymentsMade < State.TermMonths
            }, isNew: true);
        }
    }

    /// <summary>
    /// Registra una cuota como vencida con los cargos indicados (API de bajo nivel). El proceso diario usa
    /// <see cref="ProcessDelinquency"/>, que no aplica cargos en el vencimiento sino al terminar la gracia.
    /// </summary>
    public void RecordMissedPayment(int paymentNumber, DateTime dueDate, Money lateFee, int autoDefaultThresholdDays = 90, Money? penaltyInterest = null)
    {
        if (State.Status != ContractStatus.Active && State.Status != ContractStatus.PastDue)
            throw new DomainException($"Cannot record missed payment: loan status is {State.Status}");

        var inst = State.Installments.FirstOrDefault(i => i.Number == paymentNumber)
            ?? throw new DomainException($"Payment {paymentNumber} not found in schedule");

        if (inst.Status is InstallmentStatus.Paid or InstallmentStatus.PastDue)
            throw new DomainException($"Payment {paymentNumber} already processed");

        var daysOverdue = (int)(BusinessDate.Date - dueDate.Date).TotalDays;
        EmitInstallmentPastDue(inst, dueDate, daysOverdue, lateFee, penaltyInterest ?? Money.Zero(State.Principal.Currency));

        if (daysOverdue >= autoDefaultThresholdDays)
            MarkAsDefault($"Payment {daysOverdue} days overdue");
    }

    private void EmitInstallmentPastDue(InstallmentState inst, DateTime dueDate, int daysOverdue, Money lateFee, Money penalty)
    {
        var currency = State.Principal.Currency;
        var remaining = Math.Max(0m, inst.Scheduled - inst.InterestPaid - inst.PrincipalPaid);
        var interestPending = Math.Min(UnfrozenInterest(State), remaining);
        var principalPending = remaining - interestPending;

        var tentative = new PaymentMissed
        {
            AggregateId = Id,
            PaymentNumber = inst.Number,
            DueDate = dueDate,
            AmountDue = new Money(remaining, currency),
            DaysOverdue = daysOverdue,
            LateFeeApplied = lateFee,
            PenaltyInterestAccrued = penalty,
            InterestDue = inst.InterestPaid + interestPending,
            PrincipalDue = inst.PrincipalPaid + principalPending
        };
        var (overdue, since) = Arrears(ApplyEvent(State, tentative));
        Apply(tentative with { OverdueAmountAfter = overdue, PastDueSinceAfter = since }, isNew: true);
    }

    /// <summary>Monto vencido (cuotas vencidas con sus cargos) y desde cuándo, según un estado dado.</summary>
    private static (decimal Overdue, DateTime? Since) Arrears(LoanContractState state)
    {
        var pastDue = state.Installments.Where(i => i.IsPastDue).OrderBy(i => i.Number).ToList();
        return (pastDue.Sum(i => i.TotalPending), pastDue.FirstOrDefault()?.DueDate);
    }

    /// <summary>Interés devengado todavía no fijado a una cuota vencida (corresponde a la cuota en curso).</summary>
    private static decimal UnfrozenInterest(LoanContractState state) =>
        Math.Max(0m, state.AccruedInterest.Amount - state.Installments.Sum(i => i.InterestPending));

    /// <summary>
    /// Días de atraso desde el vencimiento de la cuota impaga más antigua cuya fecha ya pasó a <paramref name="asOf"/>;
    /// 0 si no hay. Se deriva del estado a esa fecha, sin depender de que el proceso de mora ya la haya registrado.
    /// </summary>
    public int DaysPastDue(DateTime asOf)
    {
        var oldest = State.Installments
            .Where(i => !i.IsPaid && i.DueDate.Date < asOf.Date)
            .OrderBy(i => i.Number).FirstOrDefault();
        return oldest is null ? 0 : (asOf.Date - oldest.DueDate.Date).Days;
    }

    /// <summary>
    /// Proceso diario de mora (D-00: el aggregate decide). Idempotente por fecha contable:
    /// 1) marca vencidas las cuotas no cubiertas cuyo vencimiento ya pasó;
    /// 2) tras la gracia, cobra el cargo fijo una vez por cuota y devenga interés moratorio diario sobre el capital vencido;
    /// 3) pasa a Default si la antigüedad alcanza el umbral.
    /// </summary>
    /// <param name="penaltyRatePercent">Tasa moratoria anual en %; 0 = sin interés moratorio.</param>
    /// <param name="lateFeeAmount">Cargo fijo por cuota vencida; 0 = sin cargo.</param>
    /// <returns>true si se emitió algún evento.</returns>
    public bool ProcessDelinquency(DateTime asOf, int graceDays, decimal penaltyRatePercent, decimal lateFeeAmount, int autoDefaultThresholdDays)
    {
        if (State.Status is not (ContractStatus.Active or ContractStatus.PastDue) || State.CurrentBalance.Amount <= 0)
            return false;

        var before = _uncommittedEvents.Count;
        var currency = State.Principal.Currency;
        var day = asOf.Date;

        // 1) Vencimientos
        foreach (var inst in State.Installments
                     .Where(i => i.Status is InstallmentStatus.Pending or InstallmentStatus.Partial && i.DueDate.Date < day)
                     .OrderBy(i => i.Number).ToList())
        {
            var current = State.Installments.First(i => i.Number == inst.Number);
            EmitInstallmentPastDue(current, current.DueDate, (day - current.DueDate.Date).Days,
                Money.Zero(currency), Money.Zero(currency));
        }

        // 2) Cargos desde que termina la gracia (sin cobro retroactivo de los días de gracia)
        foreach (var number in State.Installments.Where(i => i.IsPastDue).Select(i => i.Number).ToList())
        {
            var inst = State.Installments.First(i => i.Number == number);
            var days = (day - inst.DueDate.Date).Days;
            if (days <= graceDays) continue;

            if (!inst.LateFeeCharged && lateFeeAmount > 0m)
            {
                var fee = new LateFeeCharged
                {
                    AggregateId = Id,
                    PaymentNumber = number,
                    Amount = new Money(lateFeeAmount, currency),
                    DaysPastDue = days
                };
                var (feeOverdue, feeSince) = Arrears(ApplyEvent(State, fee));
                Apply(fee with { OverdueAmountAfter = feeOverdue, PastDueSinceAfter = feeSince }, isNew: true);
                inst = State.Installments.First(i => i.Number == number);
            }

            if (penaltyRatePercent > 0m && inst.PrincipalPending > 0m)
            {
                var start = inst.PenaltyAccruedThrough?.Date ?? inst.DueDate.Date.AddDays(graceDays);
                var penaltyDays = (day - start).Days;
                if (penaltyDays > 0)
                {
                    var amount = inst.PrincipalPending * (penaltyRatePercent / 100m / 365m) * penaltyDays;
                    var penalty = new PenaltyInterestAccrued
                    {
                        AggregateId = Id,
                        PaymentNumber = number,
                        Amount = new Money(amount, currency),
                        PrincipalBase = new Money(inst.PrincipalPending, currency),
                        PeriodStart = start,
                        PeriodEnd = day,
                        RatePercent = penaltyRatePercent
                    };
                    var (penOverdue, penSince) = Arrears(ApplyEvent(State, penalty));
                    Apply(penalty with { OverdueAmountAfter = penOverdue, PastDueSinceAfter = penSince }, isNew: true);
                }
            }
        }

        // 3) Default por antigüedad
        if (State.Status == ContractStatus.PastDue && DaysPastDue(day) >= autoDefaultThresholdDays)
            MarkAsDefault($"Payment {DaysPastDue(day)} days overdue");

        return _uncommittedEvents.Count > before;
    }

    /// <summary>Cambia cómo se recalcula el plan cuando el cliente abona a capital. No emite nada si ya es la vigente.</summary>
    /// <returns>true si se emitió <see cref="PrepaymentRecalculationChanged"/>.</returns>
    public bool ChangePrepaymentRecalculation(PrepaymentRecalculation mode)
    {
        if (State.Status is not (ContractStatus.Active or ContractStatus.PastDue))
            throw new DomainException($"Cannot change prepayment recalculation: loan status is {State.Status}");
        if (State.PrepaymentRecalculation == mode)
            return false;

        Apply(new PrepaymentRecalculationChanged
        {
            AggregateId = Id,
            Previous = State.PrepaymentRecalculation,
            New = mode
        }, isNew: true);
        return true;
    }

    /// <summary>
    /// Plan recalculado para las cuotas futuras después de un abono a capital. <paramref name="future"/> son las cuotas
    /// pendientes posteriores a la cuota en curso (ya cubierta por este pago); <paramref name="balance"/> es el capital
    /// que queda tras el pago.
    /// </summary>
    private IReadOnlyList<AmortizationEntry> RecalculateFuture(IReadOnlyList<InstallmentState> future, Money balance)
    {
        var rate = State.InterestRate;
        var currency = balance.Currency;
        var originals = State.Schedule.Entries.ToDictionary(x => x.PaymentNumber);
        var result = new List<AmortizationEntry>();

        if (State.PrepaymentRecalculation == PrepaymentRecalculation.ReduceInstallment)
        {
            // Mismo plazo: nueva cuota nivelada sobre el capital que queda, con los vencimientos originales
            // (la fecha de inicio solo sirve para calcular y se descarta).
            var fresh = PaymentSchedule.Calculate(balance, rate, future.Count, BusinessDate).Entries;
            for (var i = 0; i < future.Count; i++)
            {
                var e = fresh[i];
                result.Add(new AmortizationEntry(future[i].Number, future[i].DueDate, e.TotalPayment, e.Principal, e.Interest, e.Balance));
            }
            return result;
        }

        // Mismo monto de cuota: se simula hasta saldar el capital y se descartan las cuotas que sobran.
        var payment = future[0].Scheduled;
        var bal = balance.Amount;
        for (var i = 0; i < future.Count && bal > 0m; i++)
        {
            var interest = new Money(bal * rate.MonthlyRate, currency).Amount;
            var last = i == future.Count - 1 || bal + interest <= payment;
            var principal = last ? bal : Math.Max(0m, payment - interest);
            var total = principal + interest;
            bal -= principal;
            result.Add(new AmortizationEntry(
                future[i].Number, future[i].DueDate,
                new Money(total, currency), new Money(principal, currency), new Money(interest, currency),
                new Money(Math.Max(0m, bal), currency)));
            if (last) break;
        }
        return result;
    }

    public void MarkAsDefault(string reason)
    {
        if (State.Status == ContractStatus.Default)
            return;

        Apply(new ContractDefaulted
        {
            AggregateId = Id,
            Reason = reason,
            DaysDelinquent = DaysPastDue(BusinessDate),
            OutstandingBalance = State.CurrentBalance,
            AccruedInterest = State.AccruedInterest,
            TotalOwed = State.TotalOwed
        }, isNew: true);
    }
    
    public void Restructure(InterestRate newRate, int newTermMonths, Money forgiveAmount, string reason)
    {
        if (State.Status != ContractStatus.PastDue && State.Status != ContractStatus.Default)
            throw new DomainException("Can only restructure past-due or defaulted contracts");

        var newPrincipal = State.CurrentBalance - forgiveAmount;
        if (newPrincipal.Amount <= 0)
        {
            throw new DomainException("New balance after forgiveness must be greater than zero");
        }
        var newSchedule = PaymentSchedule.Calculate(newPrincipal, newRate, newTermMonths, BusinessDate);

        Apply(new ContractRestructured
        {
            AggregateId = Id,
            NewRate = newRate,
            NewTermMonths = newTermMonths,
            NewSchedule = newSchedule,
            ForgiveAmount = forgiveAmount,
            RestructureReason = reason
        }, isNew: true);
    }

    public void AdjustRate(decimal newReferenceRateValue, DateTime adjustedAt)
    {
        if (State.RateType == RateType.Fixed)
            throw new DomainException("Cannot adjust rate on a fixed-rate loan");

        EnsureStatus(ContractStatus.Active, "Cannot adjust rate");

        var newEffectiveRate = newReferenceRateValue + State.Spread;
        if (Math.Abs(newEffectiveRate - State.InterestRate.AnnualRate) < 0.0001m)
            return;

        var remainingEntries = State.Schedule.Entries
            .Where(e => e.DueDate >= adjustedAt.Date)
            .ToList();

        if (remainingEntries.Count <= 1)
            return;

        var newRate = new InterestRate(newEffectiveRate, RateType.Variable, State.Spread, State.ReferenceRateId);
        var newSchedule = PaymentSchedule.Calculate(State.CurrentBalance, newRate, remainingEntries.Count, adjustedAt);

        Apply(new RateAdjusted
        {
            AggregateId = Id,
            OldRate = State.InterestRate.AnnualRate,
            NewRate = newEffectiveRate,
            Spread = State.Spread,
            ReferenceRateId = State.ReferenceRateId!,
            ReferenceRateValue = newReferenceRateValue,
            AdjustedAt = adjustedAt,
            NewSchedule = newSchedule
        }, isNew: true);
    }

    #endregion

    #region Batch Operations (D-00: el aggregate decide si la operación le aplica)

    /// <summary>
    /// Devengo diario idempotente por fecha. No hace nada (sin eventos ni excepción) si el contrato no está
    /// Active, no tiene saldo, o ya devengó hasta <paramref name="asOfDate"/>.
    /// </summary>
    /// <returns>true si se emitió <see cref="InterestAccrued"/>.</returns>
    public bool TryAccrueInterest(DateTime asOfDate)
    {
        if (State.Status is not (ContractStatus.Active or ContractStatus.PastDue) || State.CurrentBalance.Amount <= 0)
            return false;

        var periodEnd = asOfDate.Date;
        var periodStart = State.LastInterestAccrualDate?.Date
            ?? State.DisbursedAt?.Date
            ?? periodEnd.AddDays(-1);

        if (periodStart >= periodEnd)
            return false;

        AccrueInterest(periodStart, periodEnd);
        return true;
    }

    /// <summary>
    /// Cuota vencida pendiente de registrar según el estado del aggregate (la más antigua que venció sin cubrirse y
    /// aún no figura como vencida), o null si no aplica.
    /// </summary>
    public OverdueInstallment? GetOverdueInstallment(DateTime asOf)
    {
        if (State.Status is not (ContractStatus.Active or ContractStatus.PastDue) || State.CurrentBalance.Amount <= 0)
            return null;

        var inst = State.Installments
            .Where(i => i.Status is InstallmentStatus.Pending or InstallmentStatus.Partial && i.DueDate.Date < asOf.Date)
            .OrderBy(i => i.Number).FirstOrDefault();
        if (inst is null)
            return null;

        return new OverdueInstallment(inst.Number, inst.DueDate, new Money(inst.RegularPending, State.Principal.Currency),
            Math.Max(0, (asOf.Date - inst.DueDate.Date).Days));
    }

    /// <summary>Referencia de tasa a consultar si el préstamo admite ajuste (Active y de tasa variable); si no, null.</summary>
    public string? AdjustableReferenceRateId =>
        State.Status == ContractStatus.Active && State.RateType == RateType.Variable
            ? State.ReferenceRateId
            : null;

    /// <summary>Ajuste de tasa variable que ignora los contratos a los que no aplica.</summary>
    /// <returns>true si se emitió <see cref="RateAdjusted"/>.</returns>
    public bool TryAdjustRate(decimal newReferenceRateValue, DateTime adjustedAt)
    {
        if (AdjustableReferenceRateId is null)
            return false;

        var before = _uncommittedEvents.Count;
        AdjustRate(newReferenceRateValue, adjustedAt);
        return _uncommittedEvents.Count > before;
    }

    #endregion

    #region Risk Classification

    /// <summary>
    /// Clasificación automática de riesgo. Ignora (sin eventos ni excepción) los contratos que no
    /// están en Active, Delinquent o Default, sin saldo o sin próxima fecha de pago.
    /// Solo emite <see cref="LoanRiskCategoryChanged"/> si la categoría cambia.
    /// </summary>
    /// <returns>true si se emitió un evento de cambio de categoría.</returns>
    public bool ClassifyRisk(DateTime asOf, RiskClassificationService classifier)
    {
        if (State.Status is not (ContractStatus.Active or ContractStatus.PastDue or ContractStatus.Default))
            return false;
        if (State.NextPaymentDue is null || State.CurrentBalance.Amount <= 0)
            return false;

        var daysOverdue = DaysPastDue(asOf);
        var (category, provision) = classifier.Classify(daysOverdue, State.CurrentBalance.Amount);

        if (State.RiskCategory == category)
            return false;

        EmitRiskCategoryChanged(category, provision, daysOverdue, asOf, isManual: false);
        return true;
    }

    /// <summary>
    /// Reclasificación manual por analista. Solo permite degradar (igual o más riesgosa que la vigente).
    /// </summary>
    /// <returns>true si se emitió un evento; false si la categoría pedida es la vigente.</returns>
    public bool ReclassifyRiskManually(LoanRiskCategory requested, DateTime asOf)
    {
        if (State.RiskCategory is { } current &&
            RiskCategoryTable.Severity(requested) < RiskCategoryTable.Severity(current))
        {
            throw new DomainException(
                $"Cannot improve risk category manually. Current: {current}, Requested: {requested}. " +
                "Improvement is automatic only.");
        }

        if (State.RiskCategory == requested)
            return false;

        var provision = State.CurrentBalance.Amount * RiskCategoryTable.GetProvisionRate(requested);
        EmitRiskCategoryChanged(requested, provision, DaysPastDue(asOf), asOf, isManual: true);
        return true;
    }

    private void EmitRiskCategoryChanged(
        LoanRiskCategory category, decimal provision, int daysOverdue, DateTime classifiedAt, bool isManual)
    {
        Apply(new LoanRiskCategoryChanged
        {
            AggregateId = Id,
            PreviousCategory = State.RiskCategory,
            NewCategory = category,
            DaysOverdue = daysOverdue,
            EstimatedProvision = provision,
            IsManual = isManual,
            ClassifiedAt = classifiedAt
        }, isNew: true);
    }

    #endregion

    #region Event Application

    private void Apply(IDomainEvent @event, bool isNew)
    {
        if (Id == Guid.Empty)
        {
            Id = @event.AggregateId;
        }

        if (isNew && @event is DomainEvent { BusinessDate: null } unstamped)
            @event = unstamped with { BusinessDate = BusinessDate.Date };

        State = ApplyEvent(State, @event);
        
        if (isNew)
        {
            if (@event is DomainEvent domainEvent)
            {
                _uncommittedEvents.Add(domainEvent with { Version = State.Version });
            }
            else
            {
                throw new InvalidOperationException(
                    $"Event {@event.GetType().Name} must inherit from DomainEvent");
            }
        }
    }

    private static LoanContractState ApplyEvent(LoanContractState state, IDomainEvent @event)
    {
        return @event switch
        {
            ContractCreated e => state with
            {
                Id = e.AggregateId,
                CustomerId = e.CustomerId,
                ProductId = e.ProductId,
                Principal = e.Principal,
                CurrentBalance = e.Principal,
                InterestRate = e.InterestRate,
                RateType = e.RateType,
                Spread = e.Spread,
                ReferenceRateId = e.ReferenceRateId,
                TermMonths = e.TermMonths,
                AmortizationMethod = e.AmortizationMethod,
                Schedule = e.Schedule,
                TotalFees = e.OriginationFee,
                OriginationFee = e.OriginationFee,
                AccruedInterest = Money.Zero(e.Principal.Currency),
                AccruedPenaltyInterest = Money.Zero(e.Principal.Currency),
                TotalSocialCapitalContributed = Money.Zero(e.Principal.Currency),
                Status = ContractStatus.Approved,
                NextPaymentDue = e.Schedule.Entries.FirstOrDefault()?.DueDate,
                Installments = InstallmentLedger.Build(e.Schedule, 0),
                PrepaymentRecalculation = e.PrepaymentRecalculation ?? PrepaymentRecalculation.ReduceTerm,
                Version = state.Version + 1
            },

            ContractApproved => state with { Version = state.Version + 1 },

            LoanDisbursed e => state with
            {
                Status = ContractStatus.Disbursing,
                DisbursedAt = e.DisbursedAt,
                Version = state.Version + 1
            },

            DisbursementConfirmed e => state with
            {
                Status = ContractStatus.Active,
                Version = state.Version + 1
            },

            DisbursementFailed => state with
            {
                Status = ContractStatus.Approved,
                DisbursedAt = null,
                Version = state.Version + 1
            },

            InterestAccrued e => state with
            {
                AccruedInterest = state.AccruedInterest + e.Amount,
                LastInterestAccrualDate = e.PeriodEnd,
                Version = state.Version + 1
            },

            PaymentApplied e => ApplyPaymentApplied(state, e),

            PrepaymentRecalculationChanged e => state with
            {
                PrepaymentRecalculation = e.New,
                Version = state.Version + 1
            },

            PaymentMissed e => ApplyPaymentMissed(state, e),

            LateFeeCharged e => state with
            {
                TotalFees = state.TotalFees + e.Amount,
                Installments = InstallmentLedger.OnLateFee(state.Installments, e),
                Version = state.Version + 1
            },

            PenaltyInterestAccrued e => state with
            {
                AccruedPenaltyInterest = state.AccruedPenaltyInterest + e.Amount,
                Installments = InstallmentLedger.OnPenalty(state.Installments, e),
                Version = state.Version + 1
            },

            ContractDefaulted e => state with
            {
                Status = ContractStatus.Default,
                DefaultedAt = e.BusinessDate ?? e.OccurredAt,
                Version = state.Version + 1
            },

            ContractRestructured e => state with
            {
                InterestRate = e.NewRate,
                TermMonths = e.NewTermMonths,
                Schedule = e.NewSchedule,
                CurrentBalance = state.CurrentBalance - e.ForgiveAmount,
                Status = ContractStatus.Active,
                PaymentsMissed = 0,
                AccruedPenaltyInterest = Money.Zero(state.Principal.Currency),
                NextPaymentDue = e.NewSchedule.Entries.FirstOrDefault()?.DueDate,
                Installments = InstallmentLedger.Build(e.NewSchedule, 0),
                Version = state.Version + 1
            },

            ContractPaidOff e => state with
            {
                Status = ContractStatus.PaidOff,
                CurrentBalance = Money.Zero(),
                AccruedInterest = Money.Zero(),
                AccruedPenaltyInterest = Money.Zero(),
                PaidOffAt = e.PaidOffAt,
                Version = state.Version + 1
            },

            RateAdjusted e => state with
            {
                InterestRate = new InterestRate(e.NewRate, state.RateType, state.Spread, state.ReferenceRateId),
                Schedule = e.NewSchedule,
                NextPaymentDue = e.NewSchedule.Entries.FirstOrDefault()?.DueDate,
                Installments = InstallmentLedger.Build(e.NewSchedule, 0),
                Version = state.Version + 1
            },

            LoanRiskCategoryChanged e => state with
            {
                RiskCategory = e.NewCategory,
                EstimatedProvision = e.EstimatedProvision,
                Version = state.Version + 1
            },

            _ => throw new InvalidOperationException($"Unknown event type: {@event.GetType().Name}")
        };
    }

    #endregion

    #region Installments (estado por cuota)

    /// <summary>Snapshots anteriores no traen las cuotas: se reconstruyen del plan y de los pagos hechos.</summary>
    private static LoanContractState EnsureInstallments(LoanContractState state) =>
        state.Installments.Count == 0 && state.Schedule?.Entries.Count > 0
            ? state with { Installments = InstallmentLedger.Build(state.Schedule, state.PaymentsMade) }
            : state;

    private static LoanContractState ApplyPaymentMissed(LoanContractState state, PaymentMissed e)
    {
        state = EnsureInstallments(state);
        var day = e.BusinessDate ?? e.OccurredAt;

        return state with
        {
            PaymentsMissed = state.PaymentsMissed + 1,
            TotalFees = state.TotalFees + e.LateFeeApplied,
            AccruedPenaltyInterest = state.AccruedPenaltyInterest + e.PenaltyInterestAccrued,
            Status = ContractStatus.PastDue,
            LastPastDueAt = day,
            MaxDaysPastDue = Math.Max(state.MaxDaysPastDue, e.DaysOverdue),
            Installments = InstallmentLedger.OnPaymentMissed(state.Installments, e),
            Version = state.Version + 1
        };
    }

    private static LoanContractState ApplyPaymentApplied(LoanContractState state, PaymentApplied e)
    {
        state = EnsureInstallments(state);
        var day = e.BusinessDate ?? e.OccurredAt;

        var installments = InstallmentLedger.OnPaymentApplied(state.Installments, e);

        var schedule = state.Schedule;
        var termMonths = state.TermMonths;
        if (e.RecalculatedEntries is { Count: > 0 } recalculated)
        {
            var first = recalculated.Min(x => x.PaymentNumber);
            schedule = new PaymentSchedule(
                schedule.Entries.Where(x => x.PaymentNumber < first).Concat(recalculated).ToList(), schedule.Method);
            termMonths = e.TermMonthsAfter ?? termMonths;
        }

        var firstOpen = installments.Where(i => !i.IsPaid).OrderBy(i => i.Number).FirstOrDefault();
        var stillPastDue = installments.Any(i => i.IsPastDue) && e.NewBalance.Amount > 0;
        var status = stillPastDue ? ContractStatus.PastDue : ContractStatus.Active;
        var cured = state.Status == ContractStatus.PastDue && status == ContractStatus.Active;

        return state with
        {
            CurrentBalance = e.NewBalance,
            AccruedInterest = state.AccruedInterest - e.InterestPaid,
            AccruedPenaltyInterest = state.AccruedPenaltyInterest - e.PenaltyInterestPaid,
            TotalFees = state.TotalFees - e.FeePaid,
            TotalSocialCapitalContributed = state.TotalSocialCapitalContributed + e.SocialCapitalContributed,
            PaymentsMade = installments.Count(i => i.IsPaid),
            LastPaymentDate = day,
            NextPaymentDue = firstOpen?.DueDate,
            Installments = installments,
            Schedule = schedule,
            TermMonths = termMonths,
            Status = status,
            MaxDaysPastDue = Math.Max(state.MaxDaysPastDue, e.DaysPastDue ?? 0),
            LastCuredAt = cured ? day : state.LastCuredAt,
            Version = state.Version + 1
        };
    }

    #endregion

    #region Helpers

    private void EnsureStatus(ContractStatus expected, string message)
    {
        if (State.Status != expected)
            throw new DomainException($"{message}: expected {expected}, got {State.Status}");
    }

    private void EnsureStatus(params ContractStatus[] allowed)
    {
        if (!allowed.Contains(State.Status))
            throw new DomainException($"Invalid status: {State.Status}");
    }

    public void ClearUncommittedEvents() => _uncommittedEvents.Clear();

    #endregion
    
    public LoanContractAggregate(LoanContractState? snapshot, IEnumerable<IDomainEvent> events)
    {
        State = EnsureInstallments(snapshot ?? LoanContractState.Initial);
        Id = State.Id;
        
        foreach (var @event in events)
        {
            Apply(@event, isNew: false);
        }
    }
}
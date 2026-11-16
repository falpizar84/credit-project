using CreditSystem.Domain.Abstractions.Events;
using CreditSystem.Domain.Aggregates.RevolvingCredit.Events;
using CreditSystem.Domain.Enums;
using CreditSystem.Domain.Exceptions;
using CreditSystem.Domain.ValueObjects;

namespace CreditSystem.Domain.Aggregates.RevolvingCredit;

public class RevolvingCreditAggregate
{
    private readonly List<IDomainEvent> _uncommittedEvents = new();

    public Guid Id { get; private set; }
    public RevolvingCreditState State { get; private set; } = null!;
    public IReadOnlyList<IDomainEvent> UncommittedEvents => _uncommittedEvents.AsReadOnly();

    private DateTime? _businessDate;

    /// <summary>
    /// Fecha contable con la que opera el aggregate (D-08). Los repositorios la fijan al cargar. El respaldo al reloj
    /// real solo existe para aggregates construidos a mano (pruebas); el código de aplicación no depende de él.
    /// </summary>
    public DateTime BusinessDate => _businessDate ?? DateTime.UtcNow;

    /// <summary>Fija la fecha contable de las próximas operaciones (se usa solo la parte de fecha).</summary>
    public RevolvingCreditAggregate WithBusinessDate(DateTime businessDate)
    {
        _businessDate = DateTime.SpecifyKind(businessDate.Date, DateTimeKind.Utc);
        return this;
    }

    private RevolvingCreditAggregate()
    {
        State = RevolvingCreditState.Initial;
    }

    public RevolvingCreditAggregate(RevolvingCreditState? snapshot, IEnumerable<IDomainEvent> events)
    {
        State = snapshot ?? RevolvingCreditState.Initial;

        foreach (var @event in events)
        {
            Apply(@event, isNew: false);
        }
    }

    #region Factory

    public static RevolvingCreditAggregate Create(
        Guid customerId,
        Money creditLimit,
        InterestRate rate,
        decimal minimumPaymentPercentage,
        Money minimumPaymentAmount,
        int billingCycleDay,
        int gracePeriodDays,
        DateTime? businessDate = null)
    {
        if (billingCycleDay < 1 || billingCycleDay > 28)
            throw new DomainException("Billing cycle day must be between 1 and 28");

        var aggregate = new RevolvingCreditAggregate();
        if (businessDate.HasValue) aggregate.WithBusinessDate(businessDate.Value);
        var id = Guid.NewGuid();

        aggregate.Id = id;

        aggregate.Apply(new CreditLineCreated
        {
            AggregateId = id,
            CustomerId = customerId,
            CreditLimit = creditLimit,
            InterestRate = rate,
            MinimumPaymentPercentage = minimumPaymentPercentage,
            MinimumPaymentAmount = minimumPaymentAmount,
            BillingCycleDay = billingCycleDay,
            GracePeriodDays = gracePeriodDays
        }, isNew: true);

        return aggregate;
    }

    #endregion

    #region Commands

    public void Activate()
    {
        if (State.Status != RevolvingCreditStatus.Pending)
            throw new DomainException($"Cannot activate: status is {State.Status}");

        Apply(new CreditLineActivated
        {
            AggregateId = Id,
            ActivatedAt = BusinessDate
        }, isNew: true);
    }

    public void DrawFunds(Money amount, string description)
    {
        if (State.Status != RevolvingCreditStatus.Active)
            throw new DomainException($"Cannot draw funds: credit line is {State.Status}");

        if (amount.Amount <= 0)
            throw new DomainException("Draw amount must be greater than zero");

        if (amount.Amount > State.AvailableCredit.Amount)
            throw new DomainException(
                $"Insufficient credit. Available: {State.AvailableCredit.Amount}, Requested: {amount.Amount}");

        var newBalance = State.CurrentBalance + amount;
        var availableCredit = State.CreditLimit - newBalance;

        Apply(new FundsDrawn
        {
            AggregateId = Id,
            DrawId = Guid.NewGuid(),
            Amount = amount,
            Description = description,
            NewBalance = newBalance,
            AvailableCredit = availableCredit,
            DrawnAt = BusinessDate
        }, isNew: true);
    }

    /// <param name="paidAt">Fecha de negocio del pago. Si es nula se usa la hora actual.</param>
    public void ApplyPayment(Guid paymentId, Money amount, PaymentMethod method, DateTime? paidAt = null)
    {
        if (State.Status == RevolvingCreditStatus.Closed)
            throw new DomainException("Cannot apply payment: credit line is closed");

        if (amount.Amount <= 0)
            throw new DomainException("Payment amount must be greater than zero");

        var remaining = amount;
        var feesPaid = Money.Zero(amount.Currency);
        var interestPaid = Money.Zero(amount.Currency);
        var principalPaid = Money.Zero(amount.Currency);

        // 1. Pagar fees
        if (State.PendingFees.Amount > 0 && remaining.Amount > 0)
        {
            feesPaid = remaining.Amount >= State.PendingFees.Amount
                ? State.PendingFees
                : remaining;
            remaining = new Money(remaining.Amount - feesPaid.Amount, remaining.Currency);
        }

        if (State.AccruedInterest.Amount > 0 && remaining.Amount > 0)
        {
            interestPaid = remaining.Amount >= State.AccruedInterest.Amount
                ? State.AccruedInterest
                : remaining;
            remaining = new Money(remaining.Amount - interestPaid.Amount, remaining.Currency);
        }

        // 3. Pagar principal
        if (State.CurrentBalance.Amount > 0 && remaining.Amount > 0)
        {
            principalPaid = remaining.Amount >= State.CurrentBalance.Amount
                ? State.CurrentBalance
                : remaining;
        }

        var newBalance = new Money(State.CurrentBalance.Amount - principalPaid.Amount, State.CurrentBalance.Currency);
        var availableCredit = new Money(State.CreditLimit.Amount - newBalance.Amount, State.CreditLimit.Currency);

        Apply(new RevolvingPaymentApplied
        {
            AggregateId = Id,
            PaymentId = paymentId,
            TotalAmount = amount,
            InterestPaid = interestPaid,
            FeesPaid = feesPaid,
            PrincipalPaid = principalPaid,
            NewBalance = newBalance,
            AvailableCredit = availableCredit,
            Method = method,
            PaidAt = paidAt ?? BusinessDate
        }, isNew: true);

        SettleStatementsPaidBy(paymentId, amount, (paidAt ?? BusinessDate).Date);

        // Auto-unfreeze if frozen and minimum payment was received
        if (State.Status == RevolvingCreditStatus.Frozen && 
            State.CurrentMinimumPayment != null &&
            amount.Amount >= State.CurrentMinimumPayment.Amount)
        {
            Apply(new CreditLineUnfrozen
            {
                AggregateId = Id,
                Reason = "Minimum payment received",
                UnfrozenAt = BusinessDate
            }, isNew: true);
        }
    }

    public void AccrueInterest(DateTime periodStart, DateTime periodEnd)
    {
        if (State.CurrentBalance.Amount <= 0)
            return;

        if (periodStart >= periodEnd)
            return;

        var days = (periodEnd - periodStart).Days;
        if (days <= 0) return;

        var dailyInterest = State.InterestRate.CalculateDailyInterest(State.CurrentBalance);
        var totalInterest = new Money(dailyInterest.Amount * days, State.CurrentBalance.Currency);

        Apply(new RevolvingInterestAccrued
        {
            AggregateId = Id,
            Amount = totalInterest,
            AverageBalance = State.CurrentBalance,
            PeriodStart = periodStart,
            PeriodEnd = periodEnd
        }, isNew: true);
    }

    /// <summary>
    /// Devengo diario idempotente por fecha. No hace nada si la línea no está Active/Frozen, no tiene saldo
    /// o ya devengó hasta <paramref name="asOfDate"/>.
    /// </summary>
    /// <returns>true si se emitió <see cref="RevolvingInterestAccrued"/>.</returns>
    public bool TryAccrueInterest(DateTime asOfDate)
    {
        if (State.Status is not (RevolvingCreditStatus.Active or RevolvingCreditStatus.Frozen))
            return false;
        if (State.CurrentBalance.Amount <= 0)
            return false;

        var periodEnd = asOfDate.Date;
        var periodStart = State.LastInterestAccrualDate?.Date
            ?? State.ActivatedAt?.Date
            ?? periodEnd.AddDays(-1);

        if (periodStart >= periodEnd)
            return false;

        var before = _uncommittedEvents.Count;
        AccrueInterest(periodStart, periodEnd);
        return _uncommittedEvents.Count > before;
    }

    /// <summary>
    /// Regla vigente (decisión de producto, ver design.md): un único pago >= mínimo, con fecha de negocio en o
    /// antes del vencimiento, cumple el estado de cuenta. Un pago tardío nunca lo cumple, y un estado ya
    /// registrado como perdido tampoco se cumple después. Pagos acumulados, orden de asignación y reversos
    /// quedan para un cambio posterior.
    /// </summary>
    private void SettleStatementsPaidBy(Guid paymentId, Money amount, DateTime paymentDate)
    {
        var settled = State.OpenStatements
            .Where(s => !s.MissedRecorded
                        && paymentDate <= s.DueDate.Date
                        && amount.Amount >= s.MinimumPayment.Amount)
            .OrderBy(s => s.DueDate)
            .ToList();

        foreach (var statement in settled)
        {
            Apply(new RevolvingStatementSettled
            {
                AggregateId = Id,
                StatementId = statement.StatementId,
                PaymentId = paymentId,
                SettledAt = paymentDate
            }, isNew: true);
        }
    }

    /// <summary>
    /// Registra como perdidos los estados de cuenta vencidos (vencimiento anterior a <paramref name="asOfDate"/>)
    /// que no se cumplieron. Idempotente: cada estado de cuenta se registra una sola vez.
    /// </summary>
    /// <returns>Cantidad de <see cref="RevolvingPaymentMissed"/> emitidos.</returns>
    public int TryRecordMissedPayments(DateTime asOfDate)
    {
        if (State.Status is not (RevolvingCreditStatus.Active or RevolvingCreditStatus.Frozen))
            return 0;

        var overdue = State.OpenStatements
            .Where(s => !s.MissedRecorded && s.DueDate.Date < asOfDate.Date)
            .OrderBy(s => s.DueDate)
            .ToList();

        foreach (var statement in overdue)
        {
            Apply(new RevolvingPaymentMissed
            {
                AggregateId = Id,
                StatementId = statement.StatementId,
                DueDate = statement.DueDate,
                MinimumPayment = statement.MinimumPayment,
                DetectedAt = asOfDate.Date,
                ConsecutiveMissedPayments = State.ConsecutiveMissedPayments + 1
            }, isNew: true);
        }

        return overdue.Count;
    }

    /// <summary>Días de atraso del estado de cuenta incumplido más antiguo a <paramref name="asOfDate"/>; 0 si no hay.</summary>
    public int OldestDaysOverdue(DateTime asOfDate)
    {
        var oldest = State.OpenStatements
            .Where(s => s.MissedRecorded)
            .Select(s => (DateTime?)s.DueDate)
            .Min();
        return oldest is null ? 0 : Math.Max(0, (int)(asOfDate.Date - oldest.Value.Date).TotalDays);
    }

    /// <summary>
    /// Genera el estado de cuenta si la línea está Active/Frozen y su próxima fecha de corte ya llegó.
    /// </summary>
    /// <returns>true si se emitió <see cref="StatementGenerated"/>.</returns>
    public bool TryGenerateStatement(DateTime asOfDate)
    {
        if (State.Status is not (RevolvingCreditStatus.Active or RevolvingCreditStatus.Frozen))
            return false;
        if (State.NextStatementDate is not { } nextStatement || nextStatement.Date > asOfDate.Date)
            return false;

        GenerateStatement(asOfDate.Date);
        return true;
    }

    public void GenerateStatement(DateTime? statementDateOverride = null)
    {
        if (State.Status != RevolvingCreditStatus.Active && State.Status != RevolvingCreditStatus.Frozen)
            throw new DomainException($"Cannot generate statement: status is {State.Status}");

        var statementDate = (statementDateOverride ?? BusinessDate).Date;
        var dueDate = statementDate.AddDays(State.GracePeriodDays);

        var percentagePayment = new Money(
            State.CurrentBalance.Amount * State.MinimumPaymentPercentage / 100,
            State.CurrentBalance.Currency);

        var minimumPayment = percentagePayment.Amount > State.MinimumPaymentAmount.Amount
            ? percentagePayment
            : State.MinimumPaymentAmount;

        // Cap minimum payment at total owed
        if (State.TotalOwed.Amount < minimumPayment.Amount)
        {
            minimumPayment = State.TotalOwed;
        }

        if (State.TotalOwed.Amount <= 0)
        {
            minimumPayment = Money.Zero(State.CreditLimit.Currency);
        }

        var generated = new StatementGenerated
        {
            AggregateId = Id,
            StatementId = Guid.NewGuid(),
            StatementDate = statementDate,
            DueDate = dueDate,
            PreviousBalance = State.CurrentBalance,
            Purchases = Money.Zero(State.CreditLimit.Currency),
            Payments = Money.Zero(State.CreditLimit.Currency),
            InterestCharged = State.AccruedInterest,
            FeesCharged = State.PendingFees,
            NewBalance = State.TotalOwed,
            MinimumPayment = minimumPayment
        };
        Apply(generated, isNew: true);

        // Sin mínimo exigible el estado de cuenta nace cumplido y no puede generar mora.
        if (minimumPayment.Amount <= 0)
        {
            Apply(new RevolvingStatementSettled
            {
                AggregateId = Id,
                StatementId = generated.StatementId,
                PaymentId = null,
                SettledAt = statementDate
            }, isNew: true);
        }
    }

    public void Freeze(string reason)
    {
        if (State.Status != RevolvingCreditStatus.Active)
            throw new DomainException($"Cannot freeze: status is {State.Status}");

        Apply(new CreditLineFrozen
        {
            AggregateId = Id,
            Reason = reason,
            FrozenAt = BusinessDate
        }, isNew: true);
    }

    public void Unfreeze(string reason)
    {
        if (State.Status != RevolvingCreditStatus.Frozen)
            throw new DomainException($"Cannot unfreeze: status is {State.Status}");

        Apply(new CreditLineUnfrozen
        {
            AggregateId = Id,
            Reason = reason,
            UnfrozenAt = BusinessDate
        }, isNew: true);
    }

    public void ChangeCreditLimit(Money newLimit, string reason)
    {
        if (State.Status == RevolvingCreditStatus.Closed)
            throw new DomainException("Cannot change limit: credit line is closed");

        if (newLimit.Amount < State.CurrentBalance.Amount)
            throw new DomainException(
                $"New limit ({newLimit.Amount}) cannot be less than current balance ({State.CurrentBalance.Amount})");

        Apply(new CreditLimitChanged
        {
            AggregateId = Id,
            PreviousLimit = State.CreditLimit,
            NewLimit = newLimit,
            Reason = reason
        }, isNew: true);
    }

    public void Close(string reason)
    {
        if (State.Status == RevolvingCreditStatus.Closed)
            return;

        if (State.CurrentBalance.Amount > 0)
            throw new DomainException("Cannot close: balance must be zero");

        Apply(new CreditLineClosed
        {
            AggregateId = Id,
            Reason = reason,
            FinalBalance = State.CurrentBalance,
            ClosedAt = BusinessDate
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
        }
    }

    private static RevolvingCreditState ApplyEvent(RevolvingCreditState state, IDomainEvent @event)
    {
        return @event switch
        {
            CreditLineCreated e => state with
            {
                Id = e.AggregateId,
                CustomerId = e.CustomerId,
                CreditLimit = e.CreditLimit,
                AvailableCredit = e.CreditLimit,
                CurrentBalance = Money.Zero(e.CreditLimit.Currency),
                AccruedInterest = Money.Zero(e.CreditLimit.Currency),
                PendingFees = Money.Zero(e.CreditLimit.Currency),
                InterestRate = e.InterestRate,
                MinimumPaymentPercentage = e.MinimumPaymentPercentage,
                MinimumPaymentAmount = e.MinimumPaymentAmount,
                BillingCycleDay = e.BillingCycleDay,
                GracePeriodDays = e.GracePeriodDays,
                Status = RevolvingCreditStatus.Pending,
                Version = state.Version + 1
            },

            CreditLineActivated e => state with
            {
                Status = RevolvingCreditStatus.Active,
                ActivatedAt = e.ActivatedAt,
                NextStatementDate = CalculateNextStatementDate(e.ActivatedAt, state.BillingCycleDay),
                Version = state.Version + 1
            },

            FundsDrawn e => state with
            {
                CurrentBalance = e.NewBalance,
                AvailableCredit = e.AvailableCredit,
                Version = state.Version + 1
            },

            RevolvingPaymentApplied e => state with
            {
                CurrentBalance = e.NewBalance,
                AvailableCredit = e.AvailableCredit,
                AccruedInterest = new Money(state.AccruedInterest.Amount - e.InterestPaid.Amount, state.AccruedInterest.Currency),
                PendingFees = new Money(state.PendingFees.Amount - e.FeesPaid.Amount, state.PendingFees.Currency),
                ConsecutiveMissedPayments = 0,
                Version = state.Version + 1
            },

            RevolvingInterestAccrued e => state with
            {
                AccruedInterest = new Money(state.AccruedInterest.Amount + e.Amount.Amount, state.AccruedInterest.Currency),
                LastInterestAccrualDate = e.PeriodEnd,
                Version = state.Version + 1
            },

            StatementGenerated e => state with
            {
                LastStatementDate = e.StatementDate,
                NextStatementDate = e.StatementDate.AddMonths(1),
                PaymentDueDate = e.DueDate,
                CurrentMinimumPayment = e.MinimumPayment,
                OpenStatements = e.MinimumPayment.Amount > 0
                    ? state.OpenStatements.Append(new StatementObligation
                    {
                        StatementId = e.StatementId,
                        DueDate = e.DueDate,
                        MinimumPayment = e.MinimumPayment
                    }).ToList()
                    : state.OpenStatements,
                Version = state.Version + 1
            },

            RevolvingStatementSettled e => state with
            {
                OpenStatements = state.OpenStatements.Where(s => s.StatementId != e.StatementId).ToList(),
                Version = state.Version + 1
            },

            RevolvingPaymentMissed e => state with
            {
                OpenStatements = state.OpenStatements
                    .Select(s => s.StatementId == e.StatementId ? s with { MissedRecorded = true } : s)
                    .ToList(),
                ConsecutiveMissedPayments = e.ConsecutiveMissedPayments,
                Version = state.Version + 1
            },

            CreditLineFrozen e => state with
            {
                Status = RevolvingCreditStatus.Frozen,
                FrozenAt = e.FrozenAt,
                Version = state.Version + 1
            },

            CreditLineUnfrozen e => state with
            {
                Status = RevolvingCreditStatus.Active,
                FrozenAt = null,
                ConsecutiveMissedPayments = 0,
                Version = state.Version + 1
            },

            CreditLimitChanged e => state with
            {
                CreditLimit = e.NewLimit,
                AvailableCredit = new Money(e.NewLimit.Amount - state.CurrentBalance.Amount, e.NewLimit.Currency),
                Version = state.Version + 1
            },

            CreditLineClosed e => state with
            {
                Status = RevolvingCreditStatus.Closed,
                AvailableCredit = Money.Zero(state.CreditLimit.Currency),
                ClosedAt = e.ClosedAt,
                Version = state.Version + 1
            },

            _ => throw new InvalidOperationException($"Unknown event type: {@event.GetType().Name}")
        };
    }

    private static DateTime CalculateNextStatementDate(DateTime from, int billingCycleDay)
    {
        var daysInMonth = DateTime.DaysInMonth(from.Year, from.Month);
        var day = Math.Min(billingCycleDay, daysInMonth);
        var next = new DateTime(from.Year, from.Month, day);
        
        if (next <= from)
        {
            next = next.AddMonths(1);
            daysInMonth = DateTime.DaysInMonth(next.Year, next.Month);
            day = Math.Min(billingCycleDay, daysInMonth);
            next = new DateTime(next.Year, next.Month, day);
        }
        
        return next;
    }

    public void ClearUncommittedEvents() => _uncommittedEvents.Clear();

    #endregion
}
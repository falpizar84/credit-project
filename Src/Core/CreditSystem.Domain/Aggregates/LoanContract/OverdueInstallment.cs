using CreditSystem.Domain.ValueObjects;

namespace CreditSystem.Domain.Aggregates.LoanContract;

/// <summary>Cuota vencida determinada por el aggregate a partir de su propio estado.</summary>
public sealed record OverdueInstallment(int PaymentNumber, DateTime DueDate, Money AmountDue, int DaysOverdue);

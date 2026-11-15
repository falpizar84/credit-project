using CreditSystem.Domain.Abstractions.Events;

namespace CreditSystem.Domain.Aggregates.RevolvingCredit.Events;

/// <summary>
/// El estado de cuenta quedó cumplido: un pago >= pago mínimo con fecha de negocio en o antes del vencimiento,
/// o un estado con mínimo 0 (nace cumplido). <see cref="PaymentId"/> es nulo en el segundo caso.
/// </summary>
public record RevolvingStatementSettled : DomainEvent
{
    public Guid StatementId { get; init; }
    public Guid? PaymentId { get; init; }
    public DateTime SettledAt { get; init; }
}

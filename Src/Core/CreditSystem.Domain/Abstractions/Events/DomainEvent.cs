namespace CreditSystem.Domain.Abstractions.Events;

public abstract record DomainEvent : IDomainEvent
{
    public Guid EventId { get; init; } = Guid.NewGuid();
    public Guid AggregateId { get; init; }
    /// <summary>Instante técnico real en que se creó el evento. No se usa para decidir lógica de negocio.</summary>
    public DateTime OccurredAt { get; init; } = DateTime.UtcNow;
    /// <summary>
    /// Fecha contable (D-08) vigente cuando el aggregate decidió. Nulo en eventos anteriores a business-date:
    /// en ese caso el respaldo es la fecha de <see cref="OccurredAt"/>.
    /// </summary>
    public DateTime? BusinessDate { get; init; }
    public int Version { get; init; }
}

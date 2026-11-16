using CreditSystem.Domain.Abstractions.Events;
using CreditSystem.Domain.Aggregates.BusinessDay.Events;
using CreditSystem.Domain.Exceptions;

namespace CreditSystem.Domain.Aggregates.BusinessDay;

/// <summary>
/// D-08: la fecha contable es un concepto del dominio. Su única fuente de verdad es este stream de eventos;
/// solo avanza hacia adelante y cada avance queda auditado (quién, por qué, cuándo).
/// </summary>
public class BusinessDayAggregate
{
    public const string DefaultScope = "default";
    public const string StreamType = "BusinessDay";

    private static readonly Guid StreamNamespace = new("5b1f7c0e-3d6a-4f0b-9a52-7c4d1e8a2b90");

    private readonly List<IDomainEvent> _uncommittedEvents = new();

    public Guid Id { get; private set; }
    public BusinessDayState State { get; private set; } = BusinessDayState.Initial;
    public IReadOnlyList<IDomainEvent> UncommittedEvents => _uncommittedEvents.AsReadOnly();
    public DateOnly CurrentDate => State.CurrentDate;
    public bool IsOpen => State.IsOpen;

    private BusinessDayAggregate() { }

    /// <summary>Id determinista del stream de un ámbito: cualquier instancia lo localiza sin tabla de búsqueda.</summary>
    public static Guid StreamIdFor(string scope)
    {
        var bytes = System.Security.Cryptography.SHA1.HashData(
            StreamNamespace.ToByteArray().Concat(System.Text.Encoding.UTF8.GetBytes(scope)).ToArray());
        Span<byte> guid = stackalloc byte[16];
        bytes.AsSpan(0, 16).CopyTo(guid);
        guid[6] = (byte)((guid[6] & 0x0F) | 0x50);
        guid[8] = (byte)((guid[8] & 0x3F) | 0x80);
        return new Guid(guid);
    }

    public static BusinessDayAggregate Open(string scope, DateOnly date, string openedBy = "system")
    {
        if (string.IsNullOrWhiteSpace(scope))
            throw new DomainException("Business day scope is required");

        var aggregate = new BusinessDayAggregate { Id = StreamIdFor(scope) };
        aggregate.Apply(new BusinessDayOpened
        {
            AggregateId = aggregate.Id,
            Scope = scope,
            Date = date,
            OpenedBy = openedBy
        }, isNew: true);
        return aggregate;
    }

    public void AdvanceTo(DateOnly newDate, string advancedBy, string reason)
    {
        if (!State.IsOpen)
            throw new DomainException("Business day is not open");

        if (string.IsNullOrWhiteSpace(reason))
            throw new DomainException("A reason is required to advance the business date");

        if (newDate <= State.CurrentDate)
            throw new DomainException(
                $"Business date can only move forward: current {State.CurrentDate:yyyy-MM-dd}, requested {newDate:yyyy-MM-dd}");

        Apply(new BusinessDateAdvanced
        {
            AggregateId = Id,
            Scope = State.Scope,
            PreviousDate = State.CurrentDate,
            NewDate = newDate,
            AdvancedBy = string.IsNullOrWhiteSpace(advancedBy) ? "system" : advancedBy,
            Reason = reason
        }, isNew: true);
    }

    public void ClearUncommittedEvents() => _uncommittedEvents.Clear();

    public BusinessDayAggregate(IEnumerable<IDomainEvent> events)
    {
        foreach (var e in events)
            Apply(e, isNew: false);
    }

    private void Apply(IDomainEvent @event, bool isNew)
    {
        if (Id == Guid.Empty)
            Id = @event.AggregateId;

        State = ApplyEvent(State, @event);

        if (isNew)
        {
            if (@event is not DomainEvent domainEvent)
                throw new InvalidOperationException($"Event {@event.GetType().Name} must inherit from DomainEvent");
            _uncommittedEvents.Add(domainEvent with { Version = State.Version });
        }
    }

    private static BusinessDayState ApplyEvent(BusinessDayState state, IDomainEvent @event) => @event switch
    {
        BusinessDayOpened e => state with
        {
            IsOpen = true,
            Scope = e.Scope,
            CurrentDate = e.Date,
            OpenedDate = e.Date,
            Version = state.Version + 1
        },
        BusinessDateAdvanced e => state with
        {
            CurrentDate = e.NewDate,
            LastAdvance = new BusinessDateAdvance(e.PreviousDate, e.NewDate, e.AdvancedBy, e.Reason, e.OccurredAt),
            Version = state.Version + 1
        },
        _ => state
    };
}

public record BusinessDateAdvance(DateOnly From, DateOnly To, string AdvancedBy, string Reason, DateTime AdvancedAt);

public record BusinessDayState
{
    public static readonly BusinessDayState Initial = new();

    public bool IsOpen { get; init; }
    public string Scope { get; init; } = BusinessDayAggregate.DefaultScope;
    public DateOnly CurrentDate { get; init; }
    public DateOnly OpenedDate { get; init; }
    public BusinessDateAdvance? LastAdvance { get; init; }
    public int Version { get; init; }
}

namespace CreditSystem.Infrastructure.BusinessDate;

/// <summary>
/// Caché corta de la fecha contable, compartida entre scopes. Solo guarda un valor derivado del stream:
/// nunca es fuente de verdad y el avance local la invalida.
/// </summary>
public class BusinessDateCache
{
    private readonly object _lock = new();
    private DateOnly _date;
    private DateTime _expiresAt = DateTime.MinValue;

    public bool TryGet(out DateOnly date)
    {
        lock (_lock)
        {
            date = _date;
            return DateTime.UtcNow < _expiresAt;
        }
    }

    public void Set(DateOnly date, TimeSpan ttl)
    {
        lock (_lock)
        {
            _date = date;
            _expiresAt = DateTime.UtcNow + ttl;
        }
    }

    public void Invalidate()
    {
        lock (_lock) _expiresAt = DateTime.MinValue;
    }
}

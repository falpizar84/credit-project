using CreditSystem.Domain.Aggregates.BusinessDay;

namespace CreditSystem.Domain.Abstractions.Repositories;

public interface IBusinessDayRepository
{
    /// <summary>Devuelve el aggregate del ámbito o null si todavía no se ha abierto.</summary>
    Task<BusinessDayAggregate?> GetAsync(string scope, CancellationToken ct = default);

    /// <summary>Persiste los eventos pendientes con control de concurrencia optimista.</summary>
    Task SaveAsync(BusinessDayAggregate aggregate, CancellationToken ct = default);
}

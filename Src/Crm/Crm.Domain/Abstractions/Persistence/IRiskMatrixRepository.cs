using Crm.Domain.RiskEngine;

namespace Crm.Domain.Abstractions.Persistence;

public interface IRiskMatrixRepository
{
    Task AddAsync(RiskMatrix matrix, CancellationToken cancellationToken = default);
    Task<RiskMatrix?> GetByIdAsync(Guid id, CancellationToken cancellationToken = default);
    Task<RiskMatrix?> GetActiveAsync(CancellationToken cancellationToken = default);
    Task UpdateAsync(RiskMatrix matrix, CancellationToken cancellationToken = default);

    /// <summary>Resúmenes de matrices (sin reglas cargadas), opcionalmente filtradas por estado.</summary>
    Task<IReadOnlyList<RiskMatrix>> ListAsync(string? status = null, CancellationToken cancellationToken = default);

    /// <summary>Elimina la matriz; sus asociaciones con reglas caen en cascada pero las reglas se conservan.</summary>
    Task RemoveAsync(RiskMatrix matrix, CancellationToken cancellationToken = default);
}

using Crm.Domain.RiskEngine;

namespace Crm.Domain.Abstractions.Persistence;

public interface IRiskRulesRepository
{
    Task AddAsync(RiskRule rule, CancellationToken cancellationToken = default);
    Task<RiskRule?> GetByIdAsync(Guid id, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<RiskRule>> ListAllAsync(CancellationToken cancellationToken = default);
    Task UpdateAsync(RiskRule rule, CancellationToken cancellationToken = default);
    Task RemoveAsync(RiskRule rule, CancellationToken cancellationToken = default);

    /// <summary>Devuelve, de los ids dados, los que existen como regla.</summary>
    Task<IReadOnlySet<Guid>> GetExistingIdsAsync(IReadOnlyCollection<Guid> ids, CancellationToken cancellationToken = default);

    /// <summary>True si la regla pertenece a alguna matriz Active o Superseded.</summary>
    Task<bool> IsUsedByNonDraftMatrixAsync(Guid ruleId, CancellationToken cancellationToken = default);

    /// <summary>Matrices, en cualquier estado, que referencian la regla.</summary>
    Task<IReadOnlyList<RiskMatrixReference>> GetReferencingMatricesAsync(Guid ruleId, CancellationToken cancellationToken = default);
}

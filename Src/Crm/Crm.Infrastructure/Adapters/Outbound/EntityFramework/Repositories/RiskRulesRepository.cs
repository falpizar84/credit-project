using Crm.Domain.Abstractions.Persistence;
using Crm.Domain.RiskEngine;
using Microsoft.EntityFrameworkCore;

namespace Crm.Infrastructure.Adapters.Outbound.EntityFramework.Repositories;

public class RiskRulesRepository : IRiskRulesRepository
{
    private readonly CrmDbContext _context;

    public RiskRulesRepository(CrmDbContext context)
    {
        _context = context;
    }

    public async Task AddAsync(RiskRule rule, CancellationToken cancellationToken = default)
    {
        await _context.RiskRules.AddAsync(rule, cancellationToken);
    }

    public async Task<RiskRule?> GetByIdAsync(Guid id, CancellationToken cancellationToken = default)
    {
        return await _context.RiskRules.FirstOrDefaultAsync(r => r.Id == id, cancellationToken);
    }

    public async Task<IReadOnlyList<RiskRule>> ListAllAsync(CancellationToken cancellationToken = default)
    {
        return await _context.RiskRules.ToListAsync(cancellationToken);
    }

    public Task UpdateAsync(RiskRule rule, CancellationToken cancellationToken = default)
    {
        _context.RiskRules.Update(rule);
        return Task.CompletedTask;
    }

    public Task RemoveAsync(RiskRule rule, CancellationToken cancellationToken = default)
    {
        // Stub con solo la clave: evita arrastrar el grafo cargado (con NoTracking) al borrado.
        _context.RiskRules.Remove(new RiskRule { Id = rule.Id });
        return Task.CompletedTask;
    }

    public async Task<IReadOnlySet<Guid>> GetExistingIdsAsync(IReadOnlyCollection<Guid> ids, CancellationToken cancellationToken = default)
    {
        var existing = await _context.RiskRules
            .Where(r => ids.Contains(r.Id))
            .Select(r => r.Id)
            .ToListAsync(cancellationToken);
        return existing.ToHashSet();
    }

    public async Task<bool> IsUsedByNonDraftMatrixAsync(Guid ruleId, CancellationToken cancellationToken = default)
    {
        return await _context.RiskMatrixRules
            .AnyAsync(mr => mr.RiskRuleId == ruleId && mr.RiskMatrix.Status != RiskMatrixStatus.Draft, cancellationToken);
    }

    public async Task<IReadOnlyList<RiskMatrixReference>> GetReferencingMatricesAsync(Guid ruleId, CancellationToken cancellationToken = default)
    {
        return await _context.RiskMatrixRules
            .Where(mr => mr.RiskRuleId == ruleId)
            .Select(mr => new RiskMatrixReference(mr.RiskMatrix.Id, mr.RiskMatrix.Name, mr.RiskMatrix.Version, mr.RiskMatrix.Status))
            .Distinct()
            .ToListAsync(cancellationToken);
    }
}

using Crm.Domain.Abstractions.Persistence;
using Crm.Domain.RiskEngine;
using Microsoft.EntityFrameworkCore;

namespace Crm.Infrastructure.Adapters.Outbound.EntityFramework.Repositories;

public class RiskMatrixRepository : IRiskMatrixRepository
{
    private readonly CrmDbContext _context;

    public RiskMatrixRepository(CrmDbContext context)
    {
        _context = context;
    }

    public async Task AddAsync(RiskMatrix matrix, CancellationToken cancellationToken = default)
    {
        await _context.RiskMatrices.AddAsync(matrix, cancellationToken);
    }

    public async Task<RiskMatrix?> GetByIdAsync(Guid id, CancellationToken cancellationToken = default)
    {
        return await _context.RiskMatrices
            .Include(m => m.MatrixRules)
                .ThenInclude(mr => mr.RiskRule)
            .FirstOrDefaultAsync(m => m.Id == id, cancellationToken);
    }

    public async Task<RiskMatrix?> GetActiveAsync(CancellationToken cancellationToken = default)
    {
        return await _context.RiskMatrices
            .Include(m => m.MatrixRules)
                .ThenInclude(mr => mr.RiskRule)
            .FirstOrDefaultAsync(m => m.Status == RiskMatrixStatus.Active, cancellationToken);
    }

    public Task UpdateAsync(RiskMatrix matrix, CancellationToken cancellationToken = default)
    {
        // Persiste solo los campos de la matriz. Update() marcaría todo el grafo (MatrixRules y RiskRule), y como
        // las versiones de una matriz comparten reglas, dos matrices en la misma unidad de trabajo provocarían
        // "another instance with the same key value ... is already being tracked".
        // Las asociaciones de una matriz son inmutables una vez creada, así que no hay nada que actualizar en ellas.
        var stub = new RiskMatrix { Id = matrix.Id };
        var entry = _context.RiskMatrices.Attach(stub);
        entry.CurrentValues.SetValues(matrix);
        entry.State = EntityState.Modified;
        return Task.CompletedTask;
    }

    public async Task<IReadOnlyList<RiskMatrix>> ListAsync(string? status = null, CancellationToken cancellationToken = default)
    {
        var query = _context.RiskMatrices.AsQueryable();
        if (status is not null)
            query = query.Where(m => m.Status == status);

        return await query
            .OrderByDescending(m => m.CreatedAt)
            .ToListAsync(cancellationToken);
    }

    public Task RemoveAsync(RiskMatrix matrix, CancellationToken cancellationToken = default)
    {
        // Stub con solo la clave: el borrado en cascada de risk_matrix_rules lo hace la BD y las reglas no se tocan.
        _context.RiskMatrices.Remove(new RiskMatrix { Id = matrix.Id });
        return Task.CompletedTask;
    }
}

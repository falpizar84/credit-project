namespace CreditSystem.Domain.Abstractions.Services;

/// <summary>
/// D-08: única fuente de la fecha contable para jobs, comandos y endpoints de negocio.
/// El reloj del sistema queda solo para marcas técnicas (OccurredAt, auditoría, reintentos).
/// </summary>
public interface IBusinessDateProvider
{
    /// <summary>Fecha contable vigente. Abre el ámbito con la fecha real UTC si todavía no existe.</summary>
    Task<DateOnly> GetAsync(CancellationToken ct = default);
}

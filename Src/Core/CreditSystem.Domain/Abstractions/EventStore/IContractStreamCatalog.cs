namespace CreditSystem.Domain.Abstractions.EventStore;

/// <summary>
/// Tipos de stream tal como se guardan en <c>event_streams.stream_type</c>.
/// </summary>
public static class ContractStreamTypes
{
    public const string LoanContract = "LoanContract";
    public const string RevolvingCredit = "RevolvingCredit";
}

/// <summary>
/// Catálogo de contratos basado en el event store (D-00). Enumera los streams de un tipo sin filtrar por
/// estado ni consultar proyecciones: cada aggregate decide después si la operación le aplica.
/// </summary>
public interface IContractStreamCatalog
{
    /// <summary>
    /// Devuelve hasta <paramref name="pageSize"/> identificadores de stream del tipo dado, ordenados por id,
    /// posteriores a <paramref name="afterStreamId"/> (null para la primera página).
    /// </summary>
    Task<IReadOnlyList<Guid>> GetStreamIdsAsync(
        string streamType,
        Guid? afterStreamId,
        int pageSize,
        CancellationToken ct = default);

    /// <summary>
    /// Streams de contratos de préstamo creados para el cliente, hallados por el evento <c>ContractCreated</c>
    /// del event store (no por una proyección). No filtra por estado: cada aggregate decide.
    /// </summary>
    Task<IReadOnlyList<Guid>> GetLoanStreamIdsByCustomerAsync(Guid customerId, CancellationToken ct = default);
}

public static class ContractStreamCatalogExtensions
{
    public const int DefaultPageSize = 500;

    /// <summary>Recorre todos los streams del tipo, página a página, sin cargarlos todos en memoria.</summary>
    public static async IAsyncEnumerable<Guid> EnumerateAsync(
        this IContractStreamCatalog catalog,
        string streamType,
        int pageSize = DefaultPageSize,
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct = default)
    {
        Guid? cursor = null;
        while (true)
        {
            var page = await catalog.GetStreamIdsAsync(streamType, cursor, pageSize, ct);
            if (page.Count == 0)
                yield break;

            foreach (var id in page)
                yield return id;

            if (page.Count < pageSize)
                yield break;

            cursor = page[^1];
        }
    }
}

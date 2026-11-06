namespace Crm.Domain.RiskEngine;

/// <summary>Identifica una matriz que referencia una regla (nombre, versión y estado).</summary>
public record RiskMatrixReference(Guid Id, string Name, int Version, string Status);

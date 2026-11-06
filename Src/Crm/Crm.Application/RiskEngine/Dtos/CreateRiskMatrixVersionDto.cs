namespace Crm.Application.RiskEngine.Dtos;

/// <summary>Cambios opcionales sobre la matriz fuente; lo omitido (null) se copia de ella.</summary>
public record CreateRiskMatrixVersionDto(
    string? Name = null,
    decimal? AutoApproveThreshold = null,
    decimal? AutoRejectThreshold = null,
    List<Guid>? RuleIds = null,
    List<PricingBandDto>? PricingBands = null);

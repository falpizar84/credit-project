namespace Crm.Application.RiskEngine.Dtos;

public record RiskMatrixRuleDto(
    Guid RuleId,
    int Order,
    string Name,
    string RuleType,
    string TargetField,
    decimal Weight);

public record RiskMatrixDetailDto(
    Guid Id,
    string Name,
    int Version,
    string Status,
    decimal AutoApproveThreshold,
    decimal AutoRejectThreshold,
    DateTime CreatedAt,
    IReadOnlyList<RiskMatrixRuleDto> Rules,
    IReadOnlyList<PricingBandDto> PricingBands);

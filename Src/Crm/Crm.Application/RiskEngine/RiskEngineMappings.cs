using Crm.Application.RiskEngine.Dtos;
using Crm.Domain.RiskEngine;

namespace Crm.Application.RiskEngine;

internal static class RiskEngineMappings
{
    public static RiskRuleDto ToDto(this RiskRule rule) =>
        new(rule.Id, rule.Name, rule.RuleType, rule.TargetField, rule.Parameters, rule.Weight, rule.CreatedAt);

    public static RiskMatrixDto ToDto(this RiskMatrix matrix) =>
        new(matrix.Id, matrix.Name, matrix.Version, matrix.Status,
            matrix.AutoApproveThreshold, matrix.AutoRejectThreshold, matrix.CreatedAt);

    public static RiskMatrixDetailDto ToDetailDto(this RiskMatrix matrix) =>
        new(matrix.Id, matrix.Name, matrix.Version, matrix.Status,
            matrix.AutoApproveThreshold, matrix.AutoRejectThreshold, matrix.CreatedAt,
            matrix.MatrixRules
                .OrderBy(mr => mr.Order)
                .Select(mr => new RiskMatrixRuleDto(mr.RiskRuleId, mr.Order, mr.RiskRule.Name,
                    mr.RiskRule.RuleType, mr.RiskRule.TargetField, mr.RiskRule.Weight))
                .ToList(),
            (matrix.PricingBands ?? [])
                .Select(b => new PricingBandDto(b.MinScore, b.MaxScore, b.InterestRate, b.MaxAmount))
                .ToList());

    public static List<PricingBand>? ToDomain(this IEnumerable<PricingBandDto>? bands) =>
        bands?.Select(b => new PricingBand
        {
            MinScore = b.MinScore,
            MaxScore = b.MaxScore,
            InterestRate = b.InterestRate,
            MaxAmount = b.MaxAmount
        }).ToList();
}

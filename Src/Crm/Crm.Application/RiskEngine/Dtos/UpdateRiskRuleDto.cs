namespace Crm.Application.RiskEngine.Dtos;

public record UpdateRiskRuleDto(
    string Name,
    string RuleType,
    string TargetField,
    Dictionary<string, string> Parameters,
    decimal Weight);

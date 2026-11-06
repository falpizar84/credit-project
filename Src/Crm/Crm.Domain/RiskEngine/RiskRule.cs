using SharedKernel;

namespace Crm.Domain.RiskEngine;

public class RiskRule
{
    public Guid Id { get; set; }
    public string Name { get; set; } = null!;
    public string RuleType { get; set; } = null!;
    public string TargetField { get; set; } = null!;
    public Dictionary<string, string> Parameters { get; set; } = new();
    public decimal Weight { get; set; }
    public DateTime CreatedAt { get; set; }

    public static Result ValidateDefinition(string ruleType, decimal weight)
    {
        if (weight <= 0)
            return Result.Failure(RiskRuleError.InvalidWeight);

        if (!Domain.RiskEngine.RuleType.All.Contains(ruleType))
            return Result.Failure(RiskRuleError.UnknownType);

        return Result.Success();
    }

    public Result Update(string name, string ruleType, string targetField,
        Dictionary<string, string> parameters, decimal weight)
    {
        var validation = ValidateDefinition(ruleType, weight);
        if (validation.IsFailure)
            return validation;

        Name = name;
        RuleType = ruleType;
        TargetField = targetField;
        Parameters = parameters;
        Weight = weight;
        return Result.Success();
    }
}

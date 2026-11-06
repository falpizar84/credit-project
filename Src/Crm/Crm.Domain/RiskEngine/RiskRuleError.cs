using SharedKernel;

namespace Crm.Domain.RiskEngine;

public static class RiskRuleError
{
    public static Error NotFound(Guid id) =>
        Error.NotFound("RiskRule.NotFound", $"Risk rule with Id '{id}' was not found");

    public static readonly Error InvalidWeight =
        Error.Problem("RiskRule.InvalidWeight", "Rule weight must be greater than zero");

    public static readonly Error UnknownType =
        Error.Problem("RiskRule.UnknownType", $"Rule type must be one of: {string.Join(", ", RuleType.All)}");

    /// <summary>La regla no puede eliminarse porque alguna matriz, en cualquier estado, la referencia.</summary>
    public static Error InUse(Guid id, IReadOnlyCollection<RiskMatrixReference> referencingMatrices)
    {
        return Error.Conflict(
            "RiskRule.InUse",
            $"Risk rule '{id}' cannot be deleted because it is referenced by {referencingMatrices.Count} risk matrix(es): {Describe(referencingMatrices)}");
    }

    /// <summary>La regla no puede modificarse porque pertenece a una matriz Active o Superseded.</summary>
    public static Error NotEditableInUse(Guid id, IReadOnlyCollection<RiskMatrixReference> referencingMatrices)
    {
        return Error.Conflict(
            "RiskRule.NotEditableInUse",
            $"Risk rule '{id}' cannot be modified because it belongs to non-draft risk matrix(es): {Describe(referencingMatrices)}");
    }

    private static string Describe(IEnumerable<RiskMatrixReference> matrices) =>
        string.Join(", ", matrices
            .OrderBy(m => m.Name).ThenBy(m => m.Version)
            .Select(m => $"'{m.Name}' (version {m.Version}, {m.Status})"));
}

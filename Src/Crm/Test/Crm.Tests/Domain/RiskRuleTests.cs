using Crm.Domain.RiskEngine;
using FluentAssertions;

namespace Crm.Tests.Domain;

public class RiskRuleTests
{
    private static RiskRule NewRule() => new()
    {
        Id = Guid.NewGuid(),
        Name = "Score",
        RuleType = RuleType.RangeCheck,
        TargetField = "CreditScore",
        Parameters = new() { ["min"] = "300" },
        Weight = 1m
    };

    [Fact]
    public void Update_with_valid_data_changes_all_fields()
    {
        var rule = NewRule();

        var result = rule.Update("Income", RuleType.ThresholdCheck, "MonthlyIncome",
            new() { ["threshold"] = "1000" }, 2.5m);

        result.IsSuccess.Should().BeTrue();
        rule.Name.Should().Be("Income");
        rule.RuleType.Should().Be(RuleType.ThresholdCheck);
        rule.TargetField.Should().Be("MonthlyIncome");
        rule.Parameters.Should().ContainKey("threshold");
        rule.Weight.Should().Be(2.5m);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void Update_with_non_positive_weight_fails_and_keeps_state(decimal weight)
    {
        var rule = NewRule();

        var result = rule.Update("Other", RuleType.RangeCheck, "X", new(), weight);

        result.IsFailure.Should().BeTrue();
        result.Error.Should().Be(RiskRuleError.InvalidWeight);
        rule.Name.Should().Be("Score");
        rule.Weight.Should().Be(1m);
    }

    [Fact]
    public void Update_with_unknown_type_fails_and_keeps_state()
    {
        var rule = NewRule();

        var result = rule.Update("Other", "Nope", "X", new(), 1m);

        result.Error.Should().Be(RiskRuleError.UnknownType);
        rule.RuleType.Should().Be(RuleType.RangeCheck);
    }

    [Fact]
    public void InUse_error_is_a_conflict_with_explicit_message_listing_each_matrix()
    {
        var id = Guid.NewGuid();
        var refs = new[]
        {
            new RiskMatrixReference(Guid.NewGuid(), "Retail", 2, RiskMatrixStatus.Active),
            new RiskMatrixReference(Guid.NewGuid(), "Retail", 1, RiskMatrixStatus.Superseded),
            new RiskMatrixReference(Guid.NewGuid(), "Pyme", 1, RiskMatrixStatus.Draft)
        };

        var error = RiskRuleError.InUse(id, refs);

        error.Code.Should().Be("RiskRule.InUse");
        error.Type.Should().Be(SharedKernel.Enums.ErrorType.Conflict);
        error.Description.Should().Contain("cannot be deleted because it is referenced");
        error.Description.Should().Contain(id.ToString());
        error.Description.Should().Contain("'Pyme' (version 1, Draft)");
        error.Description.Should().Contain("'Retail' (version 1, Superseded)");
        error.Description.Should().Contain("'Retail' (version 2, Active)");
    }

    [Fact]
    public void NotEditableInUse_error_is_a_conflict_listing_matrices()
    {
        var refs = new[] { new RiskMatrixReference(Guid.NewGuid(), "Retail", 1, RiskMatrixStatus.Active) };

        var error = RiskRuleError.NotEditableInUse(Guid.NewGuid(), refs);

        error.Code.Should().Be("RiskRule.NotEditableInUse");
        error.Type.Should().Be(SharedKernel.Enums.ErrorType.Conflict);
        error.Description.Should().Contain("'Retail' (version 1, Active)");
    }
}

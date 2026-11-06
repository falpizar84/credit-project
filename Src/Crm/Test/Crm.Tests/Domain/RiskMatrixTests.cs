using Crm.Domain.RiskEngine;
using FluentAssertions;

namespace Crm.Tests.Domain;

public class RiskMatrixTests
{
    private static readonly Guid RuleA = Guid.NewGuid();
    private static readonly Guid RuleB = Guid.NewGuid();

    private static RiskMatrix Source(string status = RiskMatrixStatus.Active, int version = 3)
    {
        var matrix = new RiskMatrix
        {
            Id = Guid.NewGuid(),
            Name = "Retail",
            Version = version,
            Status = status,
            AutoApproveThreshold = 80,
            AutoRejectThreshold = 40,
            PricingBands = [new PricingBand { MinScore = 40, MaxScore = 80, InterestRate = 12, MaxAmount = 5000 }]
        };
        matrix.MatrixRules.Add(new RiskMatrixRule { Id = Guid.NewGuid(), RiskMatrixId = matrix.Id, RiskRuleId = RuleB, Order = 1 });
        matrix.MatrixRules.Add(new RiskMatrixRule { Id = Guid.NewGuid(), RiskMatrixId = matrix.Id, RiskRuleId = RuleA, Order = 0 });
        return matrix;
    }

    [Theory]
    [InlineData(RiskMatrixStatus.Draft)]
    [InlineData(RiskMatrixStatus.Active)]
    [InlineData(RiskMatrixStatus.Superseded)]
    public void CreateNewVersion_without_changes_copies_source_as_draft_with_next_version(string status)
    {
        var source = Source(status);

        var result = source.CreateNewVersion();

        result.IsSuccess.Should().BeTrue();
        var next = result.Value;
        next.Id.Should().NotBe(source.Id);
        next.Status.Should().Be(RiskMatrixStatus.Draft);
        next.Version.Should().Be(4);
        next.Name.Should().Be("Retail");
        next.AutoApproveThreshold.Should().Be(80);
        next.AutoRejectThreshold.Should().Be(40);
        next.MatrixRules.OrderBy(r => r.Order).Select(r => r.RiskRuleId).Should().Equal(RuleA, RuleB);
        next.MatrixRules.Should().OnlyContain(r => r.RiskMatrixId == next.Id);
        next.PricingBands.Should().ContainSingle().Which.InterestRate.Should().Be(12);
    }

    [Fact]
    public void CreateNewVersion_does_not_modify_the_source()
    {
        var source = Source();

        var next = source.CreateNewVersion("Other", 90, 10, [RuleA], []).Value;
        next.PricingBands!.Add(new PricingBand());

        source.Status.Should().Be(RiskMatrixStatus.Active);
        source.Version.Should().Be(3);
        source.Name.Should().Be("Retail");
        source.AutoApproveThreshold.Should().Be(80);
        source.MatrixRules.Should().HaveCount(2);
        source.PricingBands.Should().ContainSingle();
    }

    [Fact]
    public void CreateNewVersion_copies_pricing_bands_instead_of_sharing_instances()
    {
        var source = Source();

        var next = source.CreateNewVersion().Value;
        next.PricingBands![0].InterestRate = 99;

        source.PricingBands![0].InterestRate.Should().Be(12);
    }

    [Fact]
    public void CreateNewVersion_applies_overrides_and_copies_the_rest()
    {
        var source = Source();
        var ruleC = Guid.NewGuid();

        var next = source.CreateNewVersion(
            name: "Retail v2",
            autoApproveThreshold: 95,
            ruleIds: [ruleC, RuleA]).Value;

        next.Name.Should().Be("Retail v2");
        next.AutoApproveThreshold.Should().Be(95);
        next.AutoRejectThreshold.Should().Be(40);
        next.MatrixRules.OrderBy(r => r.Order).Select(r => r.RiskRuleId).Should().Equal(ruleC, RuleA);
        next.PricingBands.Should().ContainSingle();
    }

    [Fact]
    public void CreateNewVersion_with_empty_bands_override_clears_bands()
    {
        var next = Source().CreateNewVersion(pricingBands: []).Value;

        next.PricingBands.Should().BeEmpty();
    }

    [Theory]
    [InlineData(50, 50)]
    [InlineData(30, 40)]
    public void CreateNewVersion_with_overlapping_thresholds_fails(decimal approve, decimal reject)
    {
        var result = Source().CreateNewVersion(autoApproveThreshold: approve, autoRejectThreshold: reject);

        result.Error.Should().Be(RiskMatrixError.OverlappingThresholds);
    }

    [Fact]
    public void CreateNewVersion_with_override_that_inverts_source_thresholds_fails()
    {
        var result = Source().CreateNewVersion(autoRejectThreshold: 85);

        result.Error.Should().Be(RiskMatrixError.OverlappingThresholds);
    }

    [Fact]
    public void CreateNewVersion_with_empty_rule_override_fails()
    {
        var result = Source().CreateNewVersion(ruleIds: []);

        result.Error.Should().Be(RiskMatrixError.NoRules);
    }

    [Fact]
    public void CreateNewVersion_from_source_without_rules_and_no_override_fails()
    {
        var source = Source();
        source.MatrixRules.Clear();

        source.CreateNewVersion().Error.Should().Be(RiskMatrixError.NoRules);
    }

    [Fact]
    public void CreateNewVersion_with_inverted_pricing_band_fails()
    {
        var result = Source().CreateNewVersion(pricingBands:
            [new PricingBand { MinScore = 90, MaxScore = 10, InterestRate = 1, MaxAmount = 1 }]);

        result.Error.Should().Be(RiskMatrixError.InvalidPricingBand);
    }

    [Fact]
    public void EnsureDeletable_allows_draft()
    {
        Source(RiskMatrixStatus.Draft).EnsureDeletable().IsSuccess.Should().BeTrue();
    }

    [Theory]
    [InlineData(RiskMatrixStatus.Active)]
    [InlineData(RiskMatrixStatus.Superseded)]
    public void EnsureDeletable_rejects_non_draft(string status)
    {
        Source(status).EnsureDeletable().Error.Should().Be(RiskMatrixError.NotEditable);
    }

    [Fact]
    public void ValidatePricingBands_accepts_null_and_valid_bands()
    {
        RiskMatrix.ValidatePricingBands(null).IsSuccess.Should().BeTrue();
        RiskMatrix.ValidatePricingBands([new PricingBand { MinScore = 10, MaxScore = 10 }]).IsSuccess.Should().BeTrue();
    }
}

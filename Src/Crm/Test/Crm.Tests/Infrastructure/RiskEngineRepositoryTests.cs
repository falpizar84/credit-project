using Crm.Domain.RiskEngine;
using Crm.Infrastructure.Adapters.Outbound.EntityFramework;
using Crm.Infrastructure.Adapters.Outbound.EntityFramework.Repositories;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Crm.Tests.Infrastructure;

[Collection(PostgresCollection.Name)]
public class RiskEngineRepositoryTests(PostgresFixture fixture) : IAsyncLifetime
{
    public Task InitializeAsync() => fixture.ResetRiskEngineAsync();
    public Task DisposeAsync() => Task.CompletedTask;

    private static RiskRule NewRule(string name = "Score") => new()
    {
        Id = Guid.CreateVersion7(),
        Name = name,
        RuleType = RuleType.RangeCheck,
        TargetField = "CreditScore",
        Parameters = new() { ["min"] = "300", ["max"] = "850" },
        Weight = 1.5m,
        CreatedAt = DateTime.UtcNow
    };

    private static RiskMatrix NewMatrix(string name, int version, string status, params RiskRule[] rules)
    {
        var matrix = new RiskMatrix
        {
            Id = Guid.CreateVersion7(),
            Name = name,
            Version = version,
            Status = status,
            AutoApproveThreshold = 80,
            AutoRejectThreshold = 40,
            CreatedAt = DateTime.UtcNow.AddSeconds(version)
        };
        var order = 0;
        foreach (var rule in rules)
            matrix.MatrixRules.Add(new RiskMatrixRule
            {
                Id = Guid.CreateVersion7(), RiskMatrixId = matrix.Id, RiskRuleId = rule.Id, Order = order++
            });
        return matrix;
    }

    private async Task SeedAsync(IEnumerable<RiskRule> rules, params RiskMatrix[] matrices)
    {
        await using var context = fixture.CreateContext();
        await context.RiskRules.AddRangeAsync(rules);
        await context.SaveChangesAsync();
        // Las matrices se insertan después de las reglas para respetar la FK.
        await context.RiskMatrices.AddRangeAsync(matrices);
        await context.SaveChangesAsync();
    }

    [Fact]
    public async Task Fk_with_restrict_blocks_deleting_a_referenced_rule_even_bypassing_the_handler()
    {
        var rule = NewRule();
        await SeedAsync([rule], NewMatrix("Retail", 1, RiskMatrixStatus.Draft, rule));

        await using var context = fixture.CreateContext();
        var act = async () => await context.Database.ExecuteSqlInterpolatedAsync(
            $"DELETE FROM risk_rules WHERE id = {rule.Id}");

        var ex = await act.Should().ThrowAsync<PostgresException>();
        ex.Which.SqlState.Should().Be(PostgresErrorCodes.ForeignKeyViolation);

        await using var verify = fixture.CreateContext();
        (await verify.RiskRules.AnyAsync(r => r.Id == rule.Id)).Should().BeTrue();
        (await verify.RiskMatrixRules.CountAsync(mr => mr.RiskRuleId == rule.Id)).Should().Be(1);
    }

    [Fact]
    public async Task RemoveAsync_deletes_an_unreferenced_rule()
    {
        var rule = NewRule();
        await SeedAsync([rule]);

        await using var context = fixture.CreateContext();
        var repo = new RiskRulesRepository(context);
        await repo.RemoveAsync(rule);
        await context.SaveChangesAsync();

        await using var verify = fixture.CreateContext();
        (await verify.RiskRules.AnyAsync(r => r.Id == rule.Id)).Should().BeFalse();
    }

    [Fact]
    public async Task UpdateAsync_persists_rule_changes_including_jsonb_parameters()
    {
        var rule = NewRule();
        await SeedAsync([rule]);

        await using (var context = fixture.CreateContext())
        {
            var repo = new RiskRulesRepository(context);
            var loaded = (await repo.GetByIdAsync(rule.Id))!;
            loaded.Update("Renamed", RuleType.ThresholdCheck, "Income", new() { ["threshold"] = "2000" }, 3m);
            await repo.UpdateAsync(loaded);
            await context.SaveChangesAsync();
        }

        await using var verify = fixture.CreateContext();
        var saved = await new RiskRulesRepository(verify).GetByIdAsync(rule.Id);
        saved!.Name.Should().Be("Renamed");
        saved.RuleType.Should().Be(RuleType.ThresholdCheck);
        saved.Parameters.Should().BeEquivalentTo(new Dictionary<string, string> { ["threshold"] = "2000" });
        saved.Weight.Should().Be(3m);
    }

    [Fact]
    public async Task GetReferencingMatricesAsync_returns_matrices_in_every_status()
    {
        var rule = NewRule();
        var other = NewRule("Other");
        await SeedAsync([rule, other],
            NewMatrix("Retail", 1, RiskMatrixStatus.Superseded, rule),
            NewMatrix("Retail", 2, RiskMatrixStatus.Active, rule, other),
            NewMatrix("Pyme", 1, RiskMatrixStatus.Draft, rule),
            NewMatrix("Unrelated", 1, RiskMatrixStatus.Active, other));

        await using var context = fixture.CreateContext();
        var refs = await new RiskRulesRepository(context).GetReferencingMatricesAsync(rule.Id);

        refs.Select(r => (r.Name, r.Version, r.Status)).Should().BeEquivalentTo(new[]
        {
            ("Retail", 1, RiskMatrixStatus.Superseded),
            ("Retail", 2, RiskMatrixStatus.Active),
            ("Pyme", 1, RiskMatrixStatus.Draft)
        });
    }

    [Fact]
    public async Task GetReferencingMatricesAsync_is_empty_for_unreferenced_rule()
    {
        var rule = NewRule();
        await SeedAsync([rule]);

        await using var context = fixture.CreateContext();
        (await new RiskRulesRepository(context).GetReferencingMatricesAsync(rule.Id)).Should().BeEmpty();
    }

    [Theory]
    [InlineData(RiskMatrixStatus.Draft, false)]
    [InlineData(RiskMatrixStatus.Active, true)]
    [InlineData(RiskMatrixStatus.Superseded, true)]
    public async Task IsUsedByNonDraftMatrixAsync_distinguishes_draft_from_active_and_superseded(string status, bool expected)
    {
        var rule = NewRule();
        await SeedAsync([rule], NewMatrix("Retail", 1, status, rule));

        await using var context = fixture.CreateContext();
        (await new RiskRulesRepository(context).IsUsedByNonDraftMatrixAsync(rule.Id)).Should().Be(expected);
    }

    [Fact]
    public async Task IsUsedByNonDraftMatrixAsync_is_false_for_unreferenced_rule()
    {
        var rule = NewRule();
        await SeedAsync([rule]);

        await using var context = fixture.CreateContext();
        (await new RiskRulesRepository(context).IsUsedByNonDraftMatrixAsync(rule.Id)).Should().BeFalse();
    }

    [Fact]
    public async Task GetExistingIdsAsync_returns_only_ids_that_exist()
    {
        var rule = NewRule();
        await SeedAsync([rule]);
        var missing = Guid.NewGuid();

        await using var context = fixture.CreateContext();
        var existing = await new RiskRulesRepository(context).GetExistingIdsAsync([rule.Id, missing]);

        existing.Should().BeEquivalentTo(new[] { rule.Id });
    }

    [Fact]
    public async Task ListAsync_filters_by_status_and_does_not_load_rules()
    {
        var rule = NewRule();
        await SeedAsync([rule],
            NewMatrix("Retail", 1, RiskMatrixStatus.Superseded, rule),
            NewMatrix("Retail", 2, RiskMatrixStatus.Active, rule),
            NewMatrix("Pyme", 1, RiskMatrixStatus.Draft, rule));

        await using var context = fixture.CreateContext();
        var repo = new RiskMatrixRepository(context);

        (await repo.ListAsync()).Should().HaveCount(3);

        var active = await repo.ListAsync(RiskMatrixStatus.Active);
        active.Should().ContainSingle().Which.Name.Should().Be("Retail");
        active[0].Version.Should().Be(2);
        active[0].MatrixRules.Should().BeEmpty("el listado es un resumen sin reglas");
    }

    [Fact]
    public async Task GetByIdAsync_loads_rules_with_their_definitions()
    {
        var rule = NewRule();
        var matrix = NewMatrix("Retail", 1, RiskMatrixStatus.Draft, rule);
        await SeedAsync([rule], matrix);

        await using var context = fixture.CreateContext();
        var loaded = await new RiskMatrixRepository(context).GetByIdAsync(matrix.Id);

        loaded!.MatrixRules.Should().ContainSingle().Which.RiskRule.Name.Should().Be("Score");
    }

    [Fact]
    public async Task RemoveAsync_deletes_draft_matrix_and_its_associations_but_keeps_the_rules()
    {
        var rule = NewRule();
        var matrix = NewMatrix("Retail", 1, RiskMatrixStatus.Draft, rule);
        await SeedAsync([rule], matrix);

        await using (var context = fixture.CreateContext())
        {
            var repo = new RiskMatrixRepository(context);
            var loaded = (await repo.GetByIdAsync(matrix.Id))!;
            await repo.RemoveAsync(loaded);
            await context.SaveChangesAsync();
        }

        await using var verify = fixture.CreateContext();
        (await verify.RiskMatrices.AnyAsync(m => m.Id == matrix.Id)).Should().BeFalse();
        (await verify.RiskMatrixRules.AnyAsync(mr => mr.RiskMatrixId == matrix.Id)).Should().BeFalse();
        (await verify.RiskRules.AnyAsync(r => r.Id == rule.Id)).Should().BeTrue();
    }

    [Fact]
    public async Task PricingBands_round_trip_through_jsonb()
    {
        var rule = NewRule();
        var matrix = NewMatrix("Retail", 1, RiskMatrixStatus.Draft, rule);
        matrix.PricingBands =
        [
            new PricingBand { MinScore = 40, MaxScore = 60, InterestRate = 18.5m, MaxAmount = 1000 },
            new PricingBand { MinScore = 60, MaxScore = 80, InterestRate = 12m, MaxAmount = 5000 }
        ];
        await SeedAsync([rule], matrix);

        await using var context = fixture.CreateContext();
        var loaded = await new RiskMatrixRepository(context).GetByIdAsync(matrix.Id);

        loaded!.PricingBands.Should().BeEquivalentTo(matrix.PricingBands);
    }

    [Fact]
    public async Task UpdateAsync_of_two_matrices_sharing_a_rule_in_one_unit_of_work_persists_both()
    {
        // Regresión: activar una nueva versión actualiza la vigente (Superseded) y la nueva (Active) juntas,
        // y ambas referencian la misma regla. Update() sobre el grafo completo lanzaba un conflicto de identidad en EF.
        var rule = NewRule();
        var v1 = NewMatrix("Retail", 1, RiskMatrixStatus.Active, rule);
        var v2 = NewMatrix("Retail", 2, RiskMatrixStatus.Draft, rule);
        v1.PricingBands = [new PricingBand { MinScore = 1, MaxScore = 2, InterestRate = 3, MaxAmount = 4 }];
        await SeedAsync([rule], v1, v2);

        await using (var context = fixture.CreateContext())
        {
            var repo = new RiskMatrixRepository(context);
            var current = (await repo.GetByIdAsync(v1.Id))!;
            var next = (await repo.GetByIdAsync(v2.Id))!;

            current.Status = RiskMatrixStatus.Superseded;
            await repo.UpdateAsync(current);
            next.Activate();
            await repo.UpdateAsync(next);
            await context.SaveChangesAsync();
        }

        await using var verify = fixture.CreateContext();
        var repoVerify = new RiskMatrixRepository(verify);
        var savedV1 = (await repoVerify.GetByIdAsync(v1.Id))!;
        (await repoVerify.GetByIdAsync(v2.Id))!.Status.Should().Be(RiskMatrixStatus.Active);
        savedV1.Status.Should().Be(RiskMatrixStatus.Superseded);
        savedV1.PricingBands.Should().ContainSingle("actualizar el estado no debe perder las bandas");
        savedV1.MatrixRules.Should().ContainSingle("las asociaciones no se tocan");
    }
}

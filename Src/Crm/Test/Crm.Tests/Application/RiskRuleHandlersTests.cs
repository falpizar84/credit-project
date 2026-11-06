using Crm.Application.RiskEngine;
using Crm.Application.RiskEngine.Dtos;
using Crm.Domain.RiskEngine;
using FluentAssertions;
using NSubstitute;
using SharedKernel.Enums;

namespace Crm.Tests.Application;

public class RiskRuleHandlersTests
{
    private readonly RiskEngineTestContext _ctx = new();

    // ---------- List / Get ----------

    [Fact]
    public async Task List_returns_all_rules()
    {
        _ctx.Rules.ListAllAsync(Arg.Any<CancellationToken>())
            .Returns([RiskEngineTestContext.Rule(name: "B"), RiskEngineTestContext.Rule(name: "A")]);

        var result = await new ListRiskRulesQueryHandler(_ctx.UnitOfWork).Handle(new ListRiskRulesQuery(), default);

        result.IsSuccess.Should().BeTrue();
        result.Value.Select(r => r.Name).Should().Equal("A", "B");
    }

    [Fact]
    public async Task Get_returns_rule()
    {
        var rule = RiskEngineTestContext.Rule();
        _ctx.Rules.GetByIdAsync(rule.Id, Arg.Any<CancellationToken>()).Returns(rule);

        var result = await new GetRiskRuleByIdQueryHandler(_ctx.UnitOfWork).Handle(new GetRiskRuleByIdQuery(rule.Id), default);

        result.Value.Id.Should().Be(rule.Id);
        result.Value.Weight.Should().Be(1m);
    }

    [Fact]
    public async Task Get_unknown_rule_is_not_found()
    {
        var id = Guid.NewGuid();

        var result = await new GetRiskRuleByIdQueryHandler(_ctx.UnitOfWork).Handle(new GetRiskRuleByIdQuery(id), default);

        result.Error.Code.Should().Be("RiskRule.NotFound");
        result.Error.Type.Should().Be(ErrorType.NotFound);
    }

    // ---------- Create ----------

    [Theory]
    [InlineData(0, "RangeCheck", "RiskRule.InvalidWeight")]
    [InlineData(-2, "RangeCheck", "RiskRule.InvalidWeight")]
    [InlineData(1, "Nope", "RiskRule.UnknownType")]
    public async Task Create_rejects_invalid_definition_without_persisting(decimal weight, string type, string code)
    {
        var dto = new CreateRiskRuleDto("R", type, "Field", new(), weight);

        var result = await new CreateRiskRuleCommandHandler(_ctx.UnitOfWork).Handle(new CreateRiskRuleCommand(dto), default);

        result.Error.Code.Should().Be(code);
        await _ctx.Rules.DidNotReceiveWithAnyArgs().AddAsync(default!, default);
        await _ctx.UnitOfWork.DidNotReceiveWithAnyArgs().SaveChangesAsync(default);
    }

    [Fact]
    public async Task Create_persists_valid_rule()
    {
        var dto = new CreateRiskRuleDto("R", RuleType.EnumCheck, "Field", new() { ["allowed"] = "a,b" }, 2m);

        var result = await new CreateRiskRuleCommandHandler(_ctx.UnitOfWork).Handle(new CreateRiskRuleCommand(dto), default);

        result.IsSuccess.Should().BeTrue();
        await _ctx.Rules.Received(1).AddAsync(Arg.Is<RiskRule>(r => r.Name == "R" && r.Weight == 2m), Arg.Any<CancellationToken>());
        await _ctx.UnitOfWork.Received(1).SaveChangesAsync(Arg.Any<CancellationToken>());
    }

    // ---------- Update ----------

    private static UpdateRiskRuleDto ValidUpdate() =>
        new("Renamed", RuleType.ThresholdCheck, "Income", new() { ["threshold"] = "1000" }, 3m);

    [Fact]
    public async Task Update_succeeds_for_rule_not_in_any_matrix()
    {
        var rule = RiskEngineTestContext.Rule();
        _ctx.Rules.GetByIdAsync(rule.Id, Arg.Any<CancellationToken>()).Returns(rule);
        _ctx.Rules.IsUsedByNonDraftMatrixAsync(rule.Id, Arg.Any<CancellationToken>()).Returns(false);

        var result = await new UpdateRiskRuleCommandHandler(_ctx.UnitOfWork)
            .Handle(new UpdateRiskRuleCommand(rule.Id, ValidUpdate()), default);

        result.IsSuccess.Should().BeTrue();
        result.Value.Name.Should().Be("Renamed");
        result.Value.Weight.Should().Be(3m);
        await _ctx.Rules.Received(1).UpdateAsync(rule, Arg.Any<CancellationToken>());
        await _ctx.UnitOfWork.Received(1).SaveChangesAsync(Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Update_is_rejected_with_409_and_persists_nothing_when_rule_is_in_a_non_draft_matrix()
    {
        var rule = RiskEngineTestContext.Rule();
        _ctx.Rules.GetByIdAsync(rule.Id, Arg.Any<CancellationToken>()).Returns(rule);
        _ctx.Rules.IsUsedByNonDraftMatrixAsync(rule.Id, Arg.Any<CancellationToken>()).Returns(true);
        _ctx.Rules.GetReferencingMatricesAsync(rule.Id, Arg.Any<CancellationToken>()).Returns(
        [
            new RiskMatrixReference(Guid.NewGuid(), "Retail", 2, RiskMatrixStatus.Active),
            new RiskMatrixReference(Guid.NewGuid(), "Pyme", 1, RiskMatrixStatus.Draft)
        ]);

        var result = await new UpdateRiskRuleCommandHandler(_ctx.UnitOfWork)
            .Handle(new UpdateRiskRuleCommand(rule.Id, ValidUpdate()), default);

        result.Error.Code.Should().Be("RiskRule.NotEditableInUse");
        result.Error.Type.Should().Be(ErrorType.Conflict);
        result.Error.Description.Should().Contain("'Retail' (version 2, Active)").And.NotContain("Pyme");
        rule.Name.Should().Be("Score");
        await _ctx.Rules.DidNotReceiveWithAnyArgs().UpdateAsync(default!, default);
        await _ctx.UnitOfWork.DidNotReceiveWithAnyArgs().SaveChangesAsync(default);
    }

    [Fact]
    public async Task Update_unknown_rule_is_not_found()
    {
        var result = await new UpdateRiskRuleCommandHandler(_ctx.UnitOfWork)
            .Handle(new UpdateRiskRuleCommand(Guid.NewGuid(), ValidUpdate()), default);

        result.Error.Type.Should().Be(ErrorType.NotFound);
        await _ctx.UnitOfWork.DidNotReceiveWithAnyArgs().SaveChangesAsync(default);
    }

    [Theory]
    [InlineData(0, "RangeCheck", "RiskRule.InvalidWeight")]
    [InlineData(1, "Nope", "RiskRule.UnknownType")]
    public async Task Update_with_invalid_definition_fails_without_persisting(decimal weight, string type, string code)
    {
        var rule = RiskEngineTestContext.Rule();
        _ctx.Rules.GetByIdAsync(rule.Id, Arg.Any<CancellationToken>()).Returns(rule);

        var result = await new UpdateRiskRuleCommandHandler(_ctx.UnitOfWork)
            .Handle(new UpdateRiskRuleCommand(rule.Id, new("X", type, "F", new(), weight)), default);

        result.Error.Code.Should().Be(code);
        await _ctx.UnitOfWork.DidNotReceiveWithAnyArgs().SaveChangesAsync(default);
    }

    [Fact]
    public void Update_validator_rejects_blank_fields_and_non_positive_weight()
    {
        var validator = new UpdateRiskRuleCommandValidator();

        var invalid = validator.Validate(new UpdateRiskRuleCommand(Guid.Empty, new("", "", "", new(), 0)));
        var valid = validator.Validate(new UpdateRiskRuleCommand(Guid.NewGuid(), ValidUpdate()));

        invalid.Errors.Select(e => e.PropertyName).Should().Contain(
            ["RuleId", "Dto.Name", "Dto.RuleType", "Dto.TargetField", "Dto.Weight"]);
        valid.IsValid.Should().BeTrue();
    }

    // ---------- Delete ----------

    [Fact]
    public async Task Delete_removes_rule_that_no_matrix_references()
    {
        var rule = RiskEngineTestContext.Rule();
        _ctx.Rules.GetByIdAsync(rule.Id, Arg.Any<CancellationToken>()).Returns(rule);
        _ctx.Rules.GetReferencingMatricesAsync(rule.Id, Arg.Any<CancellationToken>()).Returns([]);

        var result = await new DeleteRiskRuleCommandHandler(_ctx.UnitOfWork).Handle(new DeleteRiskRuleCommand(rule.Id), default);

        result.IsSuccess.Should().BeTrue();
        await _ctx.Rules.Received(1).RemoveAsync(rule, Arg.Any<CancellationToken>());
        await _ctx.UnitOfWork.Received(1).SaveChangesAsync(Arg.Any<CancellationToken>());
    }

    [Theory]
    [InlineData(RiskMatrixStatus.Draft)]
    [InlineData(RiskMatrixStatus.Active)]
    [InlineData(RiskMatrixStatus.Superseded)]
    public async Task Delete_is_rejected_when_any_matrix_references_the_rule_and_nothing_is_removed(string status)
    {
        var rule = RiskEngineTestContext.Rule();
        _ctx.Rules.GetByIdAsync(rule.Id, Arg.Any<CancellationToken>()).Returns(rule);
        _ctx.Rules.GetReferencingMatricesAsync(rule.Id, Arg.Any<CancellationToken>())
            .Returns([new RiskMatrixReference(Guid.NewGuid(), "Retail", 3, status)]);

        var result = await new DeleteRiskRuleCommandHandler(_ctx.UnitOfWork).Handle(new DeleteRiskRuleCommand(rule.Id), default);

        result.Error.Code.Should().Be("RiskRule.InUse");
        result.Error.Type.Should().Be(ErrorType.Conflict);
        result.Error.Description.Should().Contain("cannot be deleted because it is referenced")
            .And.Contain($"'Retail' (version 3, {status})");
        await _ctx.Rules.DidNotReceiveWithAnyArgs().RemoveAsync(default!, default);
        await _ctx.UnitOfWork.DidNotReceiveWithAnyArgs().SaveChangesAsync(default);
    }

    [Fact]
    public async Task Delete_error_lists_every_referencing_matrix()
    {
        var rule = RiskEngineTestContext.Rule();
        _ctx.Rules.GetByIdAsync(rule.Id, Arg.Any<CancellationToken>()).Returns(rule);
        _ctx.Rules.GetReferencingMatricesAsync(rule.Id, Arg.Any<CancellationToken>()).Returns(
        [
            new RiskMatrixReference(Guid.NewGuid(), "Retail", 1, RiskMatrixStatus.Superseded),
            new RiskMatrixReference(Guid.NewGuid(), "Retail", 2, RiskMatrixStatus.Active)
        ]);

        var result = await new DeleteRiskRuleCommandHandler(_ctx.UnitOfWork).Handle(new DeleteRiskRuleCommand(rule.Id), default);

        result.Error.Description.Should().Contain("2 risk matrix(es)")
            .And.Contain("'Retail' (version 1, Superseded)")
            .And.Contain("'Retail' (version 2, Active)");
    }

    [Fact]
    public async Task Delete_unknown_rule_is_not_found()
    {
        var result = await new DeleteRiskRuleCommandHandler(_ctx.UnitOfWork).Handle(new DeleteRiskRuleCommand(Guid.NewGuid()), default);

        result.Error.Type.Should().Be(ErrorType.NotFound);
        await _ctx.Rules.DidNotReceiveWithAnyArgs().RemoveAsync(default!, default);
    }
}

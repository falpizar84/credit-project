using Crm.Application.RiskEngine;
using Crm.Application.RiskEngine.Dtos;
using Crm.Domain.RiskEngine;
using FluentAssertions;
using NSubstitute;
using SharedKernel.Enums;
using static Crm.Tests.Application.RiskEngineTestContext;

namespace Crm.Tests.Application;

public class RiskMatrixHandlersTests
{
    private readonly RiskEngineTestContext _ctx = new();

    private void RulesExist(params Guid[] ids) =>
        _ctx.Rules.GetExistingIdsAsync(Arg.Any<IReadOnlyCollection<Guid>>(), Arg.Any<CancellationToken>())
            .Returns(ci => (IReadOnlySet<Guid>)ci.Arg<IReadOnlyCollection<Guid>>().Where(ids.Contains).ToHashSet());

    // ---------- List / Get ----------

    [Fact]
    public async Task List_forwards_status_filter()
    {
        _ctx.Matrices.ListAsync(RiskMatrixStatus.Active, Arg.Any<CancellationToken>())
            .Returns([Matrix(RiskMatrixStatus.Active, 2)]);

        var result = await new ListRiskMatricesQueryHandler(_ctx.UnitOfWork)
            .Handle(new ListRiskMatricesQuery(RiskMatrixStatus.Active), default);

        result.Value.Should().ContainSingle().Which.Status.Should().Be(RiskMatrixStatus.Active);
    }

    [Fact]
    public async Task List_without_status_requests_everything()
    {
        _ctx.Matrices.ListAsync(null, Arg.Any<CancellationToken>()).Returns([Matrix(), Matrix(RiskMatrixStatus.Active)]);

        var result = await new ListRiskMatricesQueryHandler(_ctx.UnitOfWork).Handle(new ListRiskMatricesQuery(), default);

        result.Value.Should().HaveCount(2);
    }

    [Theory]
    [InlineData("Draft", true)]
    [InlineData("Active", true)]
    [InlineData("Superseded", true)]
    [InlineData(null, true)]
    [InlineData("Nope", false)]
    [InlineData("active", false)]
    public void List_validator_accepts_only_known_statuses(string? status, bool valid)
    {
        new ListRiskMatricesQueryValidator().Validate(new ListRiskMatricesQuery(status)).IsValid.Should().Be(valid);
    }

    [Fact]
    public async Task Get_returns_detail_with_ordered_rules_and_bands()
    {
        var a = Rule(name: "A");
        var b = Rule(name: "B");
        var matrix = Matrix(RiskMatrixStatus.Draft, 1, b, a);
        matrix.MatrixRules.First(r => r.RiskRuleId == b.Id).Order = 1;
        matrix.MatrixRules.First(r => r.RiskRuleId == a.Id).Order = 0;
        matrix.PricingBands = [new PricingBand { MinScore = 1, MaxScore = 2, InterestRate = 3, MaxAmount = 4 }];
        _ctx.Matrices.GetByIdAsync(matrix.Id, Arg.Any<CancellationToken>()).Returns(matrix);

        var result = await new GetRiskMatrixByIdQueryHandler(_ctx.UnitOfWork).Handle(new GetRiskMatrixByIdQuery(matrix.Id), default);

        result.Value.Rules.Select(r => r.Name).Should().Equal("A", "B");
        result.Value.Rules[0].Weight.Should().Be(1m);
        result.Value.PricingBands.Should().ContainSingle().Which.Should().Be(new PricingBandDto(1, 2, 3, 4));
    }

    [Fact]
    public async Task Get_matrix_without_bands_returns_empty_list()
    {
        var matrix = Matrix(RiskMatrixStatus.Draft, 1, Rule());
        _ctx.Matrices.GetByIdAsync(matrix.Id, Arg.Any<CancellationToken>()).Returns(matrix);

        var result = await new GetRiskMatrixByIdQueryHandler(_ctx.UnitOfWork).Handle(new GetRiskMatrixByIdQuery(matrix.Id), default);

        result.Value.PricingBands.Should().BeEmpty();
    }

    [Fact]
    public async Task Get_unknown_matrix_is_not_found()
    {
        var result = await new GetRiskMatrixByIdQueryHandler(_ctx.UnitOfWork).Handle(new GetRiskMatrixByIdQuery(Guid.NewGuid()), default);

        result.Error.Code.Should().Be("RiskMatrix.NotFound");
        result.Error.Type.Should().Be(ErrorType.NotFound);
    }

    // ---------- Create ----------

    [Fact]
    public async Task Create_persists_matrix_with_pricing_bands()
    {
        var rule = Rule();
        RulesExist(rule.Id);
        var dto = new CreateRiskMatrixDto("M", 80, 40, [rule.Id], [new PricingBandDto(40, 80, 12, 5000)]);

        var result = await new CreateRiskMatrixCommandHandler(_ctx.UnitOfWork).Handle(new CreateRiskMatrixCommand(dto), default);

        result.IsSuccess.Should().BeTrue();
        result.Value.Status.Should().Be(RiskMatrixStatus.Draft);
        result.Value.Version.Should().Be(1);
        await _ctx.Matrices.Received(1).AddAsync(
            Arg.Is<RiskMatrix>(m => m.PricingBands!.Count == 1 && m.PricingBands[0].InterestRate == 12 && m.MatrixRules.Count == 1),
            Arg.Any<CancellationToken>());
        await _ctx.UnitOfWork.Received(1).SaveChangesAsync(Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Create_without_bands_still_works()
    {
        var rule = Rule();
        RulesExist(rule.Id);

        var result = await new CreateRiskMatrixCommandHandler(_ctx.UnitOfWork)
            .Handle(new CreateRiskMatrixCommand(new("M", 80, 40, [rule.Id])), default);

        result.IsSuccess.Should().BeTrue();
        await _ctx.Matrices.Received(1).AddAsync(Arg.Is<RiskMatrix>(m => m.PricingBands == null), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Create_with_unknown_rule_is_not_found_and_persists_nothing()
    {
        var known = Rule();
        var unknown = Guid.NewGuid();
        RulesExist(known.Id);

        var result = await new CreateRiskMatrixCommandHandler(_ctx.UnitOfWork)
            .Handle(new CreateRiskMatrixCommand(new("M", 80, 40, [known.Id, unknown])), default);

        result.Error.Code.Should().Be("RiskRule.NotFound");
        result.Error.Type.Should().Be(ErrorType.NotFound);
        result.Error.Description.Should().Contain(unknown.ToString());
        await _ctx.Matrices.DidNotReceiveWithAnyArgs().AddAsync(default!, default);
        await _ctx.UnitOfWork.DidNotReceiveWithAnyArgs().SaveChangesAsync(default);
    }

    [Fact]
    public async Task Create_with_empty_guid_rule_id_is_treated_as_unknown()
    {
        RulesExist();

        var result = await new CreateRiskMatrixCommandHandler(_ctx.UnitOfWork)
            .Handle(new CreateRiskMatrixCommand(new("M", 80, 40, [Guid.Empty])), default);

        result.Error.Code.Should().Be("RiskRule.NotFound");
    }

    [Theory]
    [InlineData(40, 40)]
    [InlineData(30, 40)]
    public async Task Create_with_overlapping_thresholds_fails(decimal approve, decimal reject)
    {
        var result = await new CreateRiskMatrixCommandHandler(_ctx.UnitOfWork)
            .Handle(new CreateRiskMatrixCommand(new("M", approve, reject, [Guid.NewGuid()])), default);

        result.Error.Should().Be(RiskMatrixError.OverlappingThresholds);
    }

    [Fact]
    public async Task Create_without_rules_fails()
    {
        var result = await new CreateRiskMatrixCommandHandler(_ctx.UnitOfWork)
            .Handle(new CreateRiskMatrixCommand(new("M", 80, 40, [])), default);

        result.Error.Should().Be(RiskMatrixError.NoRules);
    }

    [Fact]
    public async Task Create_with_inverted_pricing_band_fails_without_persisting()
    {
        var rule = Rule();
        RulesExist(rule.Id);

        var result = await new CreateRiskMatrixCommandHandler(_ctx.UnitOfWork).Handle(
            new CreateRiskMatrixCommand(new("M", 80, 40, [rule.Id], [new PricingBandDto(90, 10, 1, 1)])), default);

        result.Error.Should().Be(RiskMatrixError.InvalidPricingBand);
        await _ctx.UnitOfWork.DidNotReceiveWithAnyArgs().SaveChangesAsync(default);
    }

    // ---------- New version ----------

    [Fact]
    public async Task NewVersion_without_changes_clones_source_as_draft_with_next_version()
    {
        var rule = Rule();
        var source = Matrix(RiskMatrixStatus.Active, 3, rule);
        _ctx.Matrices.GetByIdAsync(source.Id, Arg.Any<CancellationToken>()).Returns(source);
        RiskMatrix? added = null;
        await _ctx.Matrices.AddAsync(Arg.Do<RiskMatrix>(m => added = m), Arg.Any<CancellationToken>());
        _ctx.Matrices.GetByIdAsync(Arg.Is<Guid>(id => id != source.Id), Arg.Any<CancellationToken>())
            .Returns(ci => { added!.MatrixRules.ToList().ForEach(mr => mr.RiskRule = rule); return added; });

        var result = await new CreateRiskMatrixVersionCommandHandler(_ctx.UnitOfWork)
            .Handle(new CreateRiskMatrixVersionCommand(source.Id, null), default);

        result.IsSuccess.Should().BeTrue();
        result.Value.Version.Should().Be(4);
        result.Value.Status.Should().Be(RiskMatrixStatus.Draft);
        result.Value.Id.Should().NotBe(source.Id);
        result.Value.Rules.Should().ContainSingle().Which.RuleId.Should().Be(rule.Id);
        source.Status.Should().Be(RiskMatrixStatus.Active);
        await _ctx.Matrices.DidNotReceive().UpdateAsync(Arg.Any<RiskMatrix>(), Arg.Any<CancellationToken>());
        await _ctx.UnitOfWork.Received(1).SaveChangesAsync(Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task NewVersion_applies_overrides()
    {
        var oldRule = Rule();
        var newRule = Rule();
        var source = Matrix(RiskMatrixStatus.Superseded, 1, oldRule);
        _ctx.Matrices.GetByIdAsync(source.Id, Arg.Any<CancellationToken>()).Returns(source);
        RulesExist(newRule.Id);
        RiskMatrix? added = null;
        await _ctx.Matrices.AddAsync(Arg.Do<RiskMatrix>(m => added = m), Arg.Any<CancellationToken>());
        _ctx.Matrices.GetByIdAsync(Arg.Is<Guid>(id => id != source.Id), Arg.Any<CancellationToken>())
            .Returns(ci => { added!.MatrixRules.ToList().ForEach(mr => mr.RiskRule = newRule); return added; });

        var changes = new CreateRiskMatrixVersionDto("Retail 2", 95, null, [newRule.Id], [new PricingBandDto(1, 2, 3, 4)]);
        var result = await new CreateRiskMatrixVersionCommandHandler(_ctx.UnitOfWork)
            .Handle(new CreateRiskMatrixVersionCommand(source.Id, changes), default);

        result.IsSuccess.Should().BeTrue();
        added!.Name.Should().Be("Retail 2");
        added.AutoApproveThreshold.Should().Be(95);
        added.AutoRejectThreshold.Should().Be(40);
        added.MatrixRules.Single().RiskRuleId.Should().Be(newRule.Id);
        added.PricingBands.Should().ContainSingle();
    }

    [Fact]
    public async Task NewVersion_of_unknown_matrix_is_not_found()
    {
        var result = await new CreateRiskMatrixVersionCommandHandler(_ctx.UnitOfWork)
            .Handle(new CreateRiskMatrixVersionCommand(Guid.NewGuid(), null), default);

        result.Error.Type.Should().Be(ErrorType.NotFound);
        await _ctx.UnitOfWork.DidNotReceiveWithAnyArgs().SaveChangesAsync(default);
    }

    [Fact]
    public async Task NewVersion_with_unknown_rule_is_not_found_and_creates_nothing()
    {
        var source = Matrix(RiskMatrixStatus.Active, 1, Rule());
        _ctx.Matrices.GetByIdAsync(source.Id, Arg.Any<CancellationToken>()).Returns(source);
        var unknown = Guid.NewGuid();
        RulesExist();

        var result = await new CreateRiskMatrixVersionCommandHandler(_ctx.UnitOfWork)
            .Handle(new CreateRiskMatrixVersionCommand(source.Id, new(RuleIds: [unknown])), default);

        result.Error.Code.Should().Be("RiskRule.NotFound");
        result.Error.Description.Should().Contain(unknown.ToString());
        await _ctx.Matrices.DidNotReceiveWithAnyArgs().AddAsync(default!, default);
    }

    [Fact]
    public async Task NewVersion_with_invalid_thresholds_fails_and_creates_nothing()
    {
        var source = Matrix(RiskMatrixStatus.Active, 1, Rule());
        _ctx.Matrices.GetByIdAsync(source.Id, Arg.Any<CancellationToken>()).Returns(source);

        var result = await new CreateRiskMatrixVersionCommandHandler(_ctx.UnitOfWork)
            .Handle(new CreateRiskMatrixVersionCommand(source.Id, new(AutoApproveThreshold: 10)), default);

        result.Error.Should().Be(RiskMatrixError.OverlappingThresholds);
        await _ctx.Matrices.DidNotReceiveWithAnyArgs().AddAsync(default!, default);
        await _ctx.UnitOfWork.DidNotReceiveWithAnyArgs().SaveChangesAsync(default);
    }

    [Fact]
    public async Task NewVersion_from_matrix_without_rules_and_no_override_fails_with_no_rules()
    {
        var source = Matrix(RiskMatrixStatus.Active); // p.ej. la matriz sembrada 'Default Matrix'
        _ctx.Matrices.GetByIdAsync(source.Id, Arg.Any<CancellationToken>()).Returns(source);

        var result = await new CreateRiskMatrixVersionCommandHandler(_ctx.UnitOfWork)
            .Handle(new CreateRiskMatrixVersionCommand(source.Id, null), default);

        result.Error.Should().Be(RiskMatrixError.NoRules);
    }

    [Fact]
    public void NewVersion_validator_rejects_blank_name_override_but_accepts_missing_changes()
    {
        var validator = new CreateRiskMatrixVersionCommandValidator();

        validator.Validate(new CreateRiskMatrixVersionCommand(Guid.NewGuid(), null)).IsValid.Should().BeTrue();
        validator.Validate(new CreateRiskMatrixVersionCommand(Guid.NewGuid(), new(Name: ""))).IsValid.Should().BeFalse();
        validator.Validate(new CreateRiskMatrixVersionCommand(Guid.Empty, null)).IsValid.Should().BeFalse();
    }

    // ---------- Delete ----------

    [Fact]
    public async Task Delete_removes_draft_matrix()
    {
        var matrix = Matrix(RiskMatrixStatus.Draft, 1, Rule());
        _ctx.Matrices.GetByIdAsync(matrix.Id, Arg.Any<CancellationToken>()).Returns(matrix);

        var result = await new DeleteRiskMatrixCommandHandler(_ctx.UnitOfWork).Handle(new DeleteRiskMatrixCommand(matrix.Id), default);

        result.IsSuccess.Should().BeTrue();
        await _ctx.Matrices.Received(1).RemoveAsync(matrix, Arg.Any<CancellationToken>());
        await _ctx.UnitOfWork.Received(1).SaveChangesAsync(Arg.Any<CancellationToken>());
    }

    [Theory]
    [InlineData(RiskMatrixStatus.Active)]
    [InlineData(RiskMatrixStatus.Superseded)]
    public async Task Delete_of_non_draft_matrix_is_rejected_as_not_editable(string status)
    {
        var matrix = Matrix(status, 1, Rule());
        _ctx.Matrices.GetByIdAsync(matrix.Id, Arg.Any<CancellationToken>()).Returns(matrix);

        var result = await new DeleteRiskMatrixCommandHandler(_ctx.UnitOfWork).Handle(new DeleteRiskMatrixCommand(matrix.Id), default);

        result.Error.Should().Be(RiskMatrixError.NotEditable);
        await _ctx.Matrices.DidNotReceiveWithAnyArgs().RemoveAsync(default!, default);
        await _ctx.UnitOfWork.DidNotReceiveWithAnyArgs().SaveChangesAsync(default);
    }

    [Fact]
    public async Task Delete_unknown_matrix_is_not_found()
    {
        var result = await new DeleteRiskMatrixCommandHandler(_ctx.UnitOfWork).Handle(new DeleteRiskMatrixCommand(Guid.NewGuid()), default);

        result.Error.Type.Should().Be(ErrorType.NotFound);
    }
}

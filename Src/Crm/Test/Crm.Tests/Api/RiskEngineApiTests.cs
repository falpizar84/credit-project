using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Crm.Application.RiskEngine.Dtos;
using Crm.Domain.RiskEngine;
using Crm.Tests.Infrastructure;
using FluentAssertions;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Crm.Tests.Api;

[Collection(PostgresCollection.Name)]
public class RiskEngineApiTests(PostgresFixture fixture) : IAsyncLifetime
{
    private RiskEngineApiHost _host = null!;
    private HttpClient Http => _host.Client;

    public async Task InitializeAsync()
    {
        await fixture.ResetRiskEngineAsync();
        _host = await RiskEngineApiHost.StartAsync(fixture.ConnectionString);
    }

    public async Task DisposeAsync() => await _host.DisposeAsync();

    // ---------- helpers ----------

    private async Task<RiskRuleDto> CreateRuleAsync(string name = "Score", decimal weight = 1m)
    {
        var response = await Http.PostAsJsonAsync("/api/v1/risk-rules",
            new CreateRiskRuleDto(name, RuleType.RangeCheck, "CreditScore", new() { ["min"] = "300" }, weight));
        response.StatusCode.Should().Be(HttpStatusCode.Created);
        return (await response.Content.ReadFromJsonAsync<RiskRuleDto>())!;
    }

    private async Task<RiskMatrixDto> CreateMatrixAsync(string name, params Guid[] ruleIds)
    {
        var response = await Http.PostAsJsonAsync("/api/v1/risk-matrices",
            new CreateRiskMatrixDto(name, 80, 40, ruleIds.ToList()));
        response.StatusCode.Should().Be(HttpStatusCode.Created);
        return (await response.Content.ReadFromJsonAsync<RiskMatrixDto>())!;
    }

    private async Task SetStatusAsync(Guid matrixId, string status)
    {
        await using var context = fixture.CreateContext();
        await context.Database.ExecuteSqlInterpolatedAsync($"UPDATE risk_matrices SET status = {status} WHERE id = {matrixId}");
    }

    private async Task<Guid> InsertRulelessMatrixAsync(string status)
    {
        var id = Guid.NewGuid();
        await using var context = fixture.CreateContext();
        await context.Database.ExecuteSqlInterpolatedAsync($@"
            INSERT INTO risk_matrices (id, name, version, status, auto_approve_threshold, auto_reject_threshold, created_at)
            VALUES ({id}, 'Default Matrix', 1, {status}, 9999, -9999, now())");
        return id;
    }

    private static async Task<JsonElement> BodyAsync(HttpResponseMessage response) =>
        (await response.Content.ReadFromJsonAsync<JsonElement>());

    private async Task<RiskMatrixDetailDto> GetMatrixAsync(Guid id)
    {
        var response = await Http.GetAsync($"/api/v1/risk-matrices/{id}");
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        return (await response.Content.ReadFromJsonAsync<RiskMatrixDetailDto>())!;
    }

    // ---------- risk rules: GET ----------

    [Fact]
    public async Task GET_rules_returns_200_with_all_rules()
    {
        await CreateRuleAsync("A");
        await CreateRuleAsync("B");

        var response = await Http.GetAsync("/api/v1/risk-rules");

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var rules = await response.Content.ReadFromJsonAsync<List<RiskRuleDto>>();
        rules!.Select(r => r.Name).Should().Equal("A", "B");
    }

    [Fact]
    public async Task GET_rule_by_id_returns_200()
    {
        var rule = await CreateRuleAsync("Only", 2.5m);

        var response = await Http.GetAsync($"/api/v1/risk-rules/{rule.Id}");

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var body = await response.Content.ReadFromJsonAsync<RiskRuleDto>();
        body!.Name.Should().Be("Only");
        body.Weight.Should().Be(2.5m);
        body.Parameters.Should().ContainKey("min");
    }

    [Fact]
    public async Task GET_unknown_rule_returns_404_with_code()
    {
        var response = await Http.GetAsync($"/api/v1/risk-rules/{Guid.NewGuid()}");

        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await BodyAsync(response)).GetProperty("code").GetString().Should().Be("RiskRule.NotFound");
    }

    // ---------- risk rules: PUT ----------

    private static UpdateRiskRuleDto Update(decimal weight = 3m) =>
        new("Renamed", RuleType.ThresholdCheck, "Income", new() { ["threshold"] = "1000" }, weight);

    [Fact]
    public async Task PUT_rule_not_in_any_matrix_returns_200_and_persists()
    {
        var rule = await CreateRuleAsync();

        var response = await Http.PutAsJsonAsync($"/api/v1/risk-rules/{rule.Id}", Update());

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var saved = await (await Http.GetAsync($"/api/v1/risk-rules/{rule.Id}")).Content.ReadFromJsonAsync<RiskRuleDto>();
        saved!.Name.Should().Be("Renamed");
        saved.RuleType.Should().Be(RuleType.ThresholdCheck);
        saved.Weight.Should().Be(3m);
    }

    [Fact]
    public async Task PUT_rule_only_in_draft_matrix_is_allowed()
    {
        var rule = await CreateRuleAsync();
        await CreateMatrixAsync("Draft one", rule.Id);

        var response = await Http.PutAsJsonAsync($"/api/v1/risk-rules/{rule.Id}", Update());

        response.StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Theory]
    [InlineData(RiskMatrixStatus.Active)]
    [InlineData(RiskMatrixStatus.Superseded)]
    public async Task PUT_rule_in_non_draft_matrix_returns_409_and_leaves_rule_unchanged(string status)
    {
        var rule = await CreateRuleAsync("Original");
        var matrix = await CreateMatrixAsync("Retail", rule.Id);
        await SetStatusAsync(matrix.Id, status);

        var response = await Http.PutAsJsonAsync($"/api/v1/risk-rules/{rule.Id}", Update());

        response.StatusCode.Should().Be(HttpStatusCode.Conflict);
        var body = await BodyAsync(response);
        body.GetProperty("code").GetString().Should().Be("RiskRule.NotEditableInUse");
        body.GetProperty("detail").GetString().Should().Contain("Retail");
        var saved = await (await Http.GetAsync($"/api/v1/risk-rules/{rule.Id}")).Content.ReadFromJsonAsync<RiskRuleDto>();
        saved!.Name.Should().Be("Original");
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public async Task PUT_rule_with_non_positive_weight_returns_400(decimal weight)
    {
        var rule = await CreateRuleAsync();

        var response = await Http.PutAsJsonAsync($"/api/v1/risk-rules/{rule.Id}", Update(weight));

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task PUT_rule_with_unknown_type_returns_400_with_code()
    {
        var rule = await CreateRuleAsync();

        var response = await Http.PutAsJsonAsync($"/api/v1/risk-rules/{rule.Id}",
            new UpdateRiskRuleDto("X", "Nope", "F", new(), 1m));

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await BodyAsync(response)).GetProperty("code").GetString().Should().Be("RiskRule.UnknownType");
    }

    [Fact]
    public async Task PUT_unknown_rule_returns_404()
    {
        var response = await Http.PutAsJsonAsync($"/api/v1/risk-rules/{Guid.NewGuid()}", Update());

        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    // ---------- risk rules: DELETE ----------

    [Fact]
    public async Task DELETE_unreferenced_rule_returns_204_and_it_disappears()
    {
        var rule = await CreateRuleAsync();

        var response = await Http.DeleteAsync($"/api/v1/risk-rules/{rule.Id}");

        response.StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await Http.GetAsync($"/api/v1/risk-rules/{rule.Id}")).StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Theory]
    [InlineData(RiskMatrixStatus.Draft)]
    [InlineData(RiskMatrixStatus.Active)]
    [InlineData(RiskMatrixStatus.Superseded)]
    public async Task DELETE_rule_referenced_by_any_matrix_returns_explicit_409_and_keeps_everything(string status)
    {
        var rule = await CreateRuleAsync();
        var matrix = await CreateMatrixAsync("Retail", rule.Id);
        await SetStatusAsync(matrix.Id, status);

        var response = await Http.DeleteAsync($"/api/v1/risk-rules/{rule.Id}");

        response.StatusCode.Should().Be(HttpStatusCode.Conflict);
        var body = await BodyAsync(response);
        body.GetProperty("status").GetInt32().Should().Be(409);
        body.GetProperty("code").GetString().Should().Be("RiskRule.InUse");
        body.GetProperty("title").GetString().Should().Be("RiskRule.InUse");
        body.GetProperty("detail").GetString().Should()
            .Contain("cannot be deleted because it is referenced")
            .And.Contain($"'Retail' (version 1, {status})");

        (await Http.GetAsync($"/api/v1/risk-rules/{rule.Id}")).StatusCode.Should().Be(HttpStatusCode.OK);
        (await GetMatrixAsync(matrix.Id)).Rules.Should().ContainSingle().Which.RuleId.Should().Be(rule.Id);
    }

    [Fact]
    public async Task DELETE_unknown_rule_returns_404()
    {
        var response = await Http.DeleteAsync($"/api/v1/risk-rules/{Guid.NewGuid()}");

        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    // ---------- risk matrices: GET ----------

    [Fact]
    public async Task GET_matrices_lists_all_and_filters_by_status()
    {
        var rule = await CreateRuleAsync();
        var draft = await CreateMatrixAsync("Draft one", rule.Id);
        var active = await CreateMatrixAsync("Active one", rule.Id);
        await SetStatusAsync(active.Id, RiskMatrixStatus.Active);

        var all = await Http.GetFromJsonAsync<List<RiskMatrixDto>>("/api/v1/risk-matrices");
        var onlyActive = await Http.GetFromJsonAsync<List<RiskMatrixDto>>("/api/v1/risk-matrices?status=Active");

        all!.Select(m => m.Id).Should().BeEquivalentTo([draft.Id, active.Id]);
        onlyActive!.Should().ContainSingle().Which.Id.Should().Be(active.Id);
    }

    [Fact]
    public async Task GET_matrices_with_unknown_status_returns_400()
    {
        var response = await Http.GetAsync("/api/v1/risk-matrices?status=Nope");

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task GET_matrix_by_id_returns_detail_with_ordered_rules_and_bands()
    {
        var first = await CreateRuleAsync("First", 1m);
        var second = await CreateRuleAsync("Second", 2m);
        var created = await Http.PostAsJsonAsync("/api/v1/risk-matrices", new CreateRiskMatrixDto(
            "Retail", 80, 40, [second.Id, first.Id], [new PricingBandDto(40, 80, 12.5m, 5000)]));
        var matrix = (await created.Content.ReadFromJsonAsync<RiskMatrixDto>())!;

        var detail = await GetMatrixAsync(matrix.Id);

        detail.Rules.Select(r => r.Name).Should().Equal("Second", "First");
        detail.Rules.Select(r => r.Order).Should().Equal(0, 1);
        detail.Rules[0].Weight.Should().Be(2m);
        detail.PricingBands.Should().ContainSingle().Which.Should().Be(new PricingBandDto(40, 80, 12.5m, 5000));
    }

    [Fact]
    public async Task GET_unknown_matrix_returns_404()
    {
        var response = await Http.GetAsync($"/api/v1/risk-matrices/{Guid.NewGuid()}");

        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await BodyAsync(response)).GetProperty("code").GetString().Should().Be("RiskMatrix.NotFound");
    }

    // ---------- risk matrices: POST create ----------

    [Fact]
    public async Task POST_matrix_with_unknown_rule_returns_404_and_creates_nothing()
    {
        var response = await Http.PostAsJsonAsync("/api/v1/risk-matrices",
            new CreateRiskMatrixDto("M", 80, 40, [Guid.NewGuid()]));

        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await Http.GetFromJsonAsync<List<RiskMatrixDto>>("/api/v1/risk-matrices"))!.Should().BeEmpty();
    }

    [Fact]
    public async Task POST_matrix_with_overlapping_thresholds_returns_400()
    {
        var rule = await CreateRuleAsync();

        var response = await Http.PostAsJsonAsync("/api/v1/risk-matrices",
            new CreateRiskMatrixDto("M", 40, 40, [rule.Id]));

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    // ---------- risk matrices: new-version ----------

    [Fact]
    public async Task POST_new_version_without_body_creates_draft_with_next_version_and_leaves_source_untouched()
    {
        var rule = await CreateRuleAsync();
        var source = await CreateMatrixAsync("Retail", rule.Id);
        await SetStatusAsync(source.Id, RiskMatrixStatus.Active);

        var response = await Http.PostAsync($"/api/v1/risk-matrices/{source.Id}/new-version", content: null);

        response.StatusCode.Should().Be(HttpStatusCode.Created);
        var created = (await response.Content.ReadFromJsonAsync<RiskMatrixDetailDto>())!;
        created.Id.Should().NotBe(source.Id);
        created.Version.Should().Be(2);
        created.Status.Should().Be(RiskMatrixStatus.Draft);
        created.Name.Should().Be("Retail");
        created.Rules.Should().ContainSingle().Which.RuleId.Should().Be(rule.Id);
        response.Headers.Location!.ToString().Should().EndWith($"/api/v1/risk-matrices/{created.Id}");

        var sourceAfter = await GetMatrixAsync(source.Id);
        sourceAfter.Status.Should().Be(RiskMatrixStatus.Active);
        sourceAfter.Version.Should().Be(1);
    }

    [Fact]
    public async Task POST_new_version_with_overrides_applies_them()
    {
        var oldRule = await CreateRuleAsync("Old");
        var newRule = await CreateRuleAsync("New");
        var source = await CreateMatrixAsync("Retail", oldRule.Id);

        var response = await Http.PostAsJsonAsync($"/api/v1/risk-matrices/{source.Id}/new-version",
            new CreateRiskMatrixVersionDto("Retail 2", 95, null, [newRule.Id], [new PricingBandDto(1, 2, 3, 4)]));

        response.StatusCode.Should().Be(HttpStatusCode.Created);
        var created = (await response.Content.ReadFromJsonAsync<RiskMatrixDetailDto>())!;
        created.Name.Should().Be("Retail 2");
        created.AutoApproveThreshold.Should().Be(95);
        created.AutoRejectThreshold.Should().Be(40);
        created.Rules.Should().ContainSingle().Which.Name.Should().Be("New");
        created.PricingBands.Should().ContainSingle();
    }

    [Fact]
    public async Task POST_new_version_with_invalid_thresholds_returns_400_and_creates_nothing()
    {
        var rule = await CreateRuleAsync();
        var source = await CreateMatrixAsync("Retail", rule.Id);

        var response = await Http.PostAsJsonAsync($"/api/v1/risk-matrices/{source.Id}/new-version",
            new CreateRiskMatrixVersionDto(AutoApproveThreshold: 10));

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await Http.GetFromJsonAsync<List<RiskMatrixDto>>("/api/v1/risk-matrices"))!.Should().ContainSingle();
    }

    [Fact]
    public async Task POST_new_version_with_unknown_rule_returns_404()
    {
        var rule = await CreateRuleAsync();
        var source = await CreateMatrixAsync("Retail", rule.Id);

        var response = await Http.PostAsJsonAsync($"/api/v1/risk-matrices/{source.Id}/new-version",
            new CreateRiskMatrixVersionDto(RuleIds: [Guid.NewGuid()]));

        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task POST_new_version_of_unknown_matrix_returns_404()
    {
        var response = await Http.PostAsync($"/api/v1/risk-matrices/{Guid.NewGuid()}/new-version", content: null);

        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task POST_new_version_of_matrix_without_rules_and_no_override_returns_400_no_rules()
    {
        var seeded = await InsertRulelessMatrixAsync(RiskMatrixStatus.Active);

        var response = await Http.PostAsync($"/api/v1/risk-matrices/{seeded}/new-version", content: null);

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await BodyAsync(response)).GetProperty("code").GetString().Should().Be("RiskMatrix.NoRules");
    }

    [Fact]
    public async Task POST_new_version_of_matrix_without_rules_succeeds_when_rules_are_supplied()
    {
        var seeded = await InsertRulelessMatrixAsync(RiskMatrixStatus.Active);
        var rule = await CreateRuleAsync();

        var response = await Http.PostAsJsonAsync($"/api/v1/risk-matrices/{seeded}/new-version",
            new CreateRiskMatrixVersionDto(AutoApproveThreshold: 80, AutoRejectThreshold: 40, RuleIds: [rule.Id]));

        response.StatusCode.Should().Be(HttpStatusCode.Created);
    }

    [Fact]
    public async Task Full_flow_new_version_then_activate_supersedes_the_source()
    {
        var rule = await CreateRuleAsync();
        var v1 = await CreateMatrixAsync("Retail", rule.Id);
        (await Http.PostAsync($"/api/v1/risk-matrices/{v1.Id}/activate", null)).StatusCode.Should().Be(HttpStatusCode.NoContent);

        var v2 = (await (await Http.PostAsync($"/api/v1/risk-matrices/{v1.Id}/new-version", null))
            .Content.ReadFromJsonAsync<RiskMatrixDetailDto>())!;
        (await GetMatrixAsync(v1.Id)).Status.Should().Be(RiskMatrixStatus.Active, "la fuente no cambia hasta activar la nueva versión");

        (await Http.PostAsync($"/api/v1/risk-matrices/{v2.Id}/activate", null)).StatusCode.Should().Be(HttpStatusCode.NoContent);

        (await GetMatrixAsync(v1.Id)).Status.Should().Be(RiskMatrixStatus.Superseded);
        (await GetMatrixAsync(v2.Id)).Status.Should().Be(RiskMatrixStatus.Active);
        var active = await Http.GetFromJsonAsync<List<RiskMatrixDto>>("/api/v1/risk-matrices?status=Active");
        active!.Should().ContainSingle().Which.Version.Should().Be(2);
    }

    [Fact]
    public async Task Activate_unknown_matrix_returns_404_problem_details()
    {
        var response = await Http.PostAsync($"/api/v1/risk-matrices/{Guid.NewGuid()}/activate", null);

        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
        var body = await BodyAsync(response);
        body.GetProperty("code").GetString().Should().Be("RiskMatrix.NotFound");
        body.GetProperty("detail").GetString().Should().Contain("was not found");
    }

    [Theory]
    [InlineData(RiskMatrixStatus.Active)]
    [InlineData(RiskMatrixStatus.Superseded)]
    public async Task Activate_non_draft_matrix_returns_422_and_keeps_status(string status)
    {
        var rule = await CreateRuleAsync();
        var matrix = await CreateMatrixAsync("Retail", rule.Id);
        await SetStatusAsync(matrix.Id, status);

        var response = await Http.PostAsync($"/api/v1/risk-matrices/{matrix.Id}/activate", null);

        response.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
        (await BodyAsync(response)).GetProperty("code").GetString().Should().Be("RiskMatrix.NotDraft");
        (await GetMatrixAsync(matrix.Id)).Status.Should().Be(status);
    }

    // ---------- risk matrices: DELETE / no PUT ----------

    [Fact]
    public async Task DELETE_draft_matrix_returns_204_and_keeps_its_rules()
    {
        var rule = await CreateRuleAsync();
        var matrix = await CreateMatrixAsync("Retail", rule.Id);

        var response = await Http.DeleteAsync($"/api/v1/risk-matrices/{matrix.Id}");

        response.StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await Http.GetAsync($"/api/v1/risk-matrices/{matrix.Id}")).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await Http.GetAsync($"/api/v1/risk-rules/{rule.Id}")).StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Theory]
    [InlineData(RiskMatrixStatus.Active)]
    [InlineData(RiskMatrixStatus.Superseded)]
    public async Task DELETE_non_draft_matrix_returns_422_and_keeps_it(string status)
    {
        var rule = await CreateRuleAsync();
        var matrix = await CreateMatrixAsync("Retail", rule.Id);
        await SetStatusAsync(matrix.Id, status);

        var response = await Http.DeleteAsync($"/api/v1/risk-matrices/{matrix.Id}");

        response.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
        (await BodyAsync(response)).GetProperty("code").GetString().Should().Be("RiskMatrix.NotEditable");
        (await GetMatrixAsync(matrix.Id)).Status.Should().Be(status);
    }

    [Fact]
    public async Task DELETE_unknown_matrix_returns_404()
    {
        var response = await Http.DeleteAsync($"/api/v1/risk-matrices/{Guid.NewGuid()}");

        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task PUT_matrix_is_not_supported_and_modifies_nothing()
    {
        var rule = await CreateRuleAsync();
        var matrix = await CreateMatrixAsync("Retail", rule.Id);

        var response = await Http.PutAsJsonAsync($"/api/v1/risk-matrices/{matrix.Id}",
            new CreateRiskMatrixDto("Changed", 90, 10, [rule.Id]));

        response.StatusCode.Should().Be(HttpStatusCode.MethodNotAllowed);
        (await GetMatrixAsync(matrix.Id)).Name.Should().Be("Retail");
    }

    [Fact]
    public void Route_table_exposes_exactly_the_risk_engine_endpoints_and_no_PUT_for_matrices()
    {
        var routes = _host.Services.GetRequiredService<EndpointDataSource>().Endpoints
            .OfType<RouteEndpoint>()
            .SelectMany(e => (e.Metadata.GetMetadata<HttpMethodMetadata>()?.HttpMethods ?? [])
                .Select(m => $"{m} {e.RoutePattern.RawText}"))
            .ToList();

        routes.Should().BeEquivalentTo(new[]
        {
            "POST api/v{version:apiVersion}/risk-rules",
            "GET api/v{version:apiVersion}/risk-rules",
            "GET api/v{version:apiVersion}/risk-rules/{id:guid}",
            "PUT api/v{version:apiVersion}/risk-rules/{id:guid}",
            "DELETE api/v{version:apiVersion}/risk-rules/{id:guid}",
            "POST api/v{version:apiVersion}/risk-matrices",
            "GET api/v{version:apiVersion}/risk-matrices",
            "GET api/v{version:apiVersion}/risk-matrices/{id:guid}",
            "POST api/v{version:apiVersion}/risk-matrices/{id:guid}/new-version",
            "POST api/v{version:apiVersion}/risk-matrices/{id:guid}/activate",
            "DELETE api/v{version:apiVersion}/risk-matrices/{id:guid}",
            "POST api/v{version:apiVersion}/risk-evaluations"
        });
        routes.Should().NotContain(r => r.StartsWith("PUT") && r.Contains("risk-matrices"));
    }
}

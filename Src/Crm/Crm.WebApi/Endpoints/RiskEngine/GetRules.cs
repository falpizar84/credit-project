using Asp.Versioning;
using Crm.Application.RiskEngine;
using Crm.Application.RiskEngine.Dtos;
using Crm.WebApi.Extensions;
using MediatR;

namespace Crm.WebApi.Endpoints.RiskEngine;

public class RiskEngineGetRules : IEndpoint
{
    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        app.MapGet("/risk-rules", async (IMediator mediator, CancellationToken ct) =>
        {
            var result = await mediator.Send(new ListRiskRulesQuery(), ct);
            return result.Match(rules => Results.Ok(rules), RiskEngineResults.FromError);
        })
        .WithName("ListRiskRules")
        .WithTags("RiskEngine")
        .Produces<IReadOnlyList<RiskRuleDto>>(StatusCodes.Status200OK)
        .WithOpenApi()
        .MapToApiVersion(new ApiVersion(1, 0));
    }
}

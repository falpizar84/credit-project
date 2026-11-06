using Asp.Versioning;
using Crm.Application.RiskEngine;
using Crm.WebApi.Extensions;
using MediatR;

namespace Crm.WebApi.Endpoints.RiskEngine;

public class RiskEngineDeleteRule : IEndpoint
{
    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        app.MapDelete("/risk-rules/{id:guid}", async (Guid id, IMediator mediator, CancellationToken ct) =>
        {
            var result = await mediator.Send(new DeleteRiskRuleCommand(id), ct);
            return result.Match(() => Results.NoContent(), RiskEngineResults.FromError);
        })
        .WithName("DeleteRiskRule")
        .WithTags("RiskEngine")
        .Produces(StatusCodes.Status204NoContent)
        .Produces(StatusCodes.Status404NotFound)
        .Produces(StatusCodes.Status409Conflict)
        .WithOpenApi()
        .MapToApiVersion(new ApiVersion(1, 0));
    }
}

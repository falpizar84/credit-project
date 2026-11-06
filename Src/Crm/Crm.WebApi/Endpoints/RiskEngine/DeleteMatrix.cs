using Asp.Versioning;
using Crm.Application.RiskEngine;
using Crm.WebApi.Extensions;
using MediatR;

namespace Crm.WebApi.Endpoints.RiskEngine;

public class RiskEngineDeleteMatrix : IEndpoint
{
    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        app.MapDelete("/risk-matrices/{id:guid}", async (Guid id, IMediator mediator, CancellationToken ct) =>
        {
            var result = await mediator.Send(new DeleteRiskMatrixCommand(id), ct);
            return result.Match(() => Results.NoContent(), RiskEngineResults.FromError);
        })
        .WithName("DeleteRiskMatrix")
        .WithTags("RiskEngine")
        .Produces(StatusCodes.Status204NoContent)
        .Produces(StatusCodes.Status404NotFound)
        .Produces(StatusCodes.Status422UnprocessableEntity)
        .WithOpenApi()
        .MapToApiVersion(new ApiVersion(1, 0));
    }
}

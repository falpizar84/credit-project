using Asp.Versioning;
using Crm.Application.RiskEngine;
using Crm.Application.RiskEngine.Dtos;
using Crm.WebApi.Extensions;
using MediatR;

namespace Crm.WebApi.Endpoints.RiskEngine;

public class RiskEngineNewMatrixVersion : IEndpoint
{
    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        app.MapPost("/risk-matrices/{id:guid}/new-version", async (
            Guid id, CreateRiskMatrixVersionDto? dto, IMediator mediator, CancellationToken ct) =>
        {
            var result = await mediator.Send(new CreateRiskMatrixVersionCommand(id, dto), ct);
            return result.Match(
                matrix => Results.Created($"/api/v1/risk-matrices/{matrix.Id}", matrix),
                RiskEngineResults.FromError);
        })
        .WithName("CreateRiskMatrixVersion")
        .WithTags("RiskEngine")
        .Produces<RiskMatrixDetailDto>(StatusCodes.Status201Created)
        .Produces(StatusCodes.Status400BadRequest)
        .Produces(StatusCodes.Status404NotFound)
        .WithOpenApi()
        .MapToApiVersion(new ApiVersion(1, 0));
    }
}

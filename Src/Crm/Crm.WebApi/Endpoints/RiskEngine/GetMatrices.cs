using Asp.Versioning;
using Crm.Application.RiskEngine;
using Crm.Application.RiskEngine.Dtos;
using Crm.WebApi.Extensions;
using MediatR;

namespace Crm.WebApi.Endpoints.RiskEngine;

public class RiskEngineGetMatrices : IEndpoint
{
    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        app.MapGet("/risk-matrices", async (string? status, IMediator mediator, CancellationToken ct) =>
        {
            var result = await mediator.Send(new ListRiskMatricesQuery(status), ct);
            return result.Match(matrices => Results.Ok(matrices), RiskEngineResults.FromError);
        })
        .WithName("ListRiskMatrices")
        .WithTags("RiskEngine")
        .Produces<IReadOnlyList<RiskMatrixDto>>(StatusCodes.Status200OK)
        .Produces(StatusCodes.Status400BadRequest)
        .WithOpenApi()
        .MapToApiVersion(new ApiVersion(1, 0));
    }
}

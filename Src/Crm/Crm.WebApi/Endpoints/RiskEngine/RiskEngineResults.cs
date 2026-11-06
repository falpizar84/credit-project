using SharedKernel;
using SharedKernel.Enums;

namespace Crm.WebApi.Endpoints.RiskEngine;

/// <summary>
/// Traduce errores del RiskEngine a respuestas HTTP: 404 no encontrado, 409 conflicto (regla en uso),
/// 422 matriz en un estado que no permite la operación (no editable / no Draft) y 400 para el resto. El mensaje explícito viaja en <c>detail</c>.
/// </summary>
internal static class RiskEngineResults
{
    public static IResult FromError(Error error)
    {
        var status = error.Type switch
        {
            ErrorType.NotFound => StatusCodes.Status404NotFound,
            ErrorType.Conflict => StatusCodes.Status409Conflict,
            _ when error.Code is "RiskMatrix.NotEditable" or "RiskMatrix.NotDraft" => StatusCodes.Status422UnprocessableEntity,
            _ => StatusCodes.Status400BadRequest
        };

        var extensions = new Dictionary<string, object?> { ["code"] = error.Code };
        if (error is ValidationError validation)
            extensions["errors"] = validation.Errors;

        return Results.Problem(
            title: error.Code,
            detail: error.Description,
            statusCode: status,
            extensions: extensions);
    }
}

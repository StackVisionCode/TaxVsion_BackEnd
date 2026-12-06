using BuildingBlocks.Results;
using BuildingBlocks.Web.Results;
using Microsoft.AspNetCore.Http;

namespace TaxVision.Postmaster.Api.Controllers;

/// <summary>Códigos de Postmaster que el mapeo compartido no conoce; el resto sigue igual.</summary>
public static class PostmasterHttpErrors
{
    public static int StatusOf(Error error) =>
        error.Code switch
        {
            // El motivo de la supresión no permite quitarla: conflicto con su estado.
            "SuppressionListEntry.ComplaintNeverLifted" or "SuppressionListEntry.NotABounce" =>
                StatusCodes.Status409Conflict,
            _ => error.ToHttpStatusCode(),
        };
}

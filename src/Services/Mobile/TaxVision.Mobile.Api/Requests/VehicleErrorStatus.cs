using BuildingBlocks.Results;
using BuildingBlocks.Web.Results;
using Microsoft.AspNetCore.Http;

namespace TaxVision.Mobile.Api.Requests;

/// <summary>
/// HTTP de los códigos nuevos de la foto y del límite de vehículos. Se resuelve aquí para no tocar el mapa común de
/// BuildingBlocks; lo demás sigue el mapa común.
/// </summary>
internal static class VehicleErrorStatus
{
    public static int Of(Error error) =>
        error.Code switch
        {
            "Vehicle.Photo.NotFound" => StatusCodes.Status404NotFound,
            "Vehicle.Photo.TooLarge" => StatusCodes.Status413PayloadTooLarge,
            "Vehicle.Photo.StorageUnavailable" => StatusCodes.Status503ServiceUnavailable,
            "Vehicle.LimitReached" => StatusCodes.Status409Conflict,
            _ => error.ToHttpStatusCode(),
        };
}

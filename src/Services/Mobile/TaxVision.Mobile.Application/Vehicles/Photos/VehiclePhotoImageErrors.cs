using BuildingBlocks.Imaging;
using BuildingBlocks.Results;
using TaxVision.Mobile.Domain.Vehicles;

namespace TaxVision.Mobile.Application.Vehicles.Photos;

/// <summary>Traduce los errores del normalizador (<c>Image.*</c>) a los códigos estables de la foto del vehículo.</summary>
public static class VehiclePhotoImageErrors
{
    public static Error ToVehiclePhoto(Error error)
    {
        var mapped = error.Code switch
        {
            BoundedImageErrors.EmptyCode => VehiclePhotoErrors.Empty,
            BoundedImageErrors.TooLargeCode => VehiclePhotoErrors.TooLarge(0),
            BoundedImageErrors.UnsupportedFormatCode => VehiclePhotoErrors.UnsupportedFormat,
            BoundedImageErrors.AnimatedCode => VehiclePhotoErrors.Animated,
            BoundedImageErrors.TooManyPixelsCode => VehiclePhotoErrors.TooManyPixels(0, 0),
            BoundedImageErrors.TooSmallCode => VehiclePhotoErrors.TooSmall(0),
            _ => VehiclePhotoErrors.Corrupt,
        };
        // Los límites reales son los del normalizador.
        return error.Params is null ? mapped with { Params = null } : mapped with { Params = error.Params };
    }
}

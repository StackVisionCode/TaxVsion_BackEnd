using BuildingBlocks.Results;

namespace TaxVision.Mobile.Domain.Vehicles;

/// <summary>Errores estables de la foto del vehículo. El cliente traduce por código y <c>params</c>.</summary>
public static class VehiclePhotoErrors
{
    public static readonly Error Empty = new("Vehicle.Photo.Empty", "Choose a photo to upload.");

    public static Error TooLarge(long maxBytes) =>
        new Error("Vehicle.Photo.TooLarge", "This photo is too large.").WithParams(("maxBytes", maxBytes));

    public static readonly Error UnsupportedFormat = new(
        "Vehicle.Photo.UnsupportedFormat",
        "This file type isn't supported. Use a JPEG, PNG or WebP image."
    );

    public static readonly Error Animated = new("Vehicle.Photo.Animated", "Animated images aren't supported.");

    public static Error TooManyPixels(long maxPixels, int maxSide) =>
        new Error("Vehicle.Photo.TooManyPixels", "This image is too big to process.").WithParams(
            ("maxPixels", maxPixels),
            ("maxSide", maxSide)
        );

    public static Error TooSmall(int minSide) =>
        new Error("Vehicle.Photo.TooSmall", "This image is too small.").WithParams(("minSide", minSide));

    public static readonly Error Corrupt = new("Vehicle.Photo.Corrupt", "This image is damaged and can't be opened.");

    public static readonly Error StorageUnavailable = new(
        "Vehicle.Photo.StorageUnavailable",
        "We couldn't save the photo right now. Try again."
    );

    public static readonly Error NotFound = new("Vehicle.Photo.NotFound", "This vehicle has no photo.");

    public static readonly Error ExternalUrlNotAllowed = new(
        "Vehicle.Photo.ExternalUrlNotAllowed",
        "Web addresses can't be used as a vehicle photo."
    );

    /// <summary>El archivo del evento ya no es la pendiente (otra subida la reemplazó).</summary>
    public static readonly Error Stale = new("Vehicle.Photo.Stale", "The photo is no longer pending.");
}

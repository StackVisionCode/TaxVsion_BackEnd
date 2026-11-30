using BuildingBlocks.Imaging;
using BuildingBlocks.Results;
using Microsoft.AspNetCore.Http;
using TaxVision.Mobile.Domain.Vehicles;

namespace TaxVision.Mobile.Api.Requests;

/// <summary>
/// Lectura del multipart de la foto del vehículo (campo <c>file</c>). El tope de la imagen vive en
/// <see cref="BoundedImageOptions"/>; el de la petición le suma margen para el sobre multipart.
/// </summary>
internal static class VehiclePhotoUpload
{
    public const long MaxInputBytes = BoundedImageOptions.DefaultMaxInputBytes;
    public const long MaxRequestBytes = MaxInputBytes + 512 * 1024;

    public static async Task<Result<byte[]>> ReadAsync(IFormFile? file, CancellationToken ct)
    {
        if (file is null || file.Length == 0)
            return Result.Failure<byte[]>(VehiclePhotoErrors.Empty);
        if (file.Length > MaxInputBytes)
            return Result.Failure<byte[]>(VehiclePhotoErrors.TooLarge(MaxInputBytes));

        using var buffer = new MemoryStream((int)file.Length);
        await file.CopyToAsync(buffer, ct);
        return Result.Success(buffer.ToArray());
    }
}

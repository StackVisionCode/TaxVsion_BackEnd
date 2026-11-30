using BuildingBlocks.Results;
using TaxVision.Mobile.Domain.Vehicles;

namespace TaxVision.Mobile.Application.Vehicles;

/// <summary>
/// Qué hace el campo heredado <c>photo</c> del cuerpo de un vehículo. Las versiones ya distribuidas de la app lo
/// reenvían en cada edición, así que ausente no borra y la URL externa nueva se rechaza (la guardada se sigue leyendo).
/// </summary>
public static class VehiclePhotoReferenceRules
{
    public const string StoragePrefix = "storage:";

    public static Result<string?> Resolve(string? requested, string? stored, bool acceptLegacyReference)
    {
        var value = string.IsNullOrWhiteSpace(requested) ? null : requested.Trim();
        if (value is null || string.Equals(value, stored, StringComparison.Ordinal))
            return Result.Success(stored);
        if (!value.StartsWith(StoragePrefix, StringComparison.Ordinal))
            return IsHttpsUrl(value)
                ? Result.Failure<string?>(VehiclePhotoErrors.ExternalUrlNotAllowed)
                : Result.Failure<string?>(VehicleErrors.InvalidPhoto);
        // Con el interruptor apagado la referencia nueva se ignora, no se rechaza: la app vieja sigue editando.
        return Result.Success(acceptLegacyReference ? value : stored);
    }

    private static bool IsHttpsUrl(string value) =>
        Uri.TryCreate(value, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps;
}

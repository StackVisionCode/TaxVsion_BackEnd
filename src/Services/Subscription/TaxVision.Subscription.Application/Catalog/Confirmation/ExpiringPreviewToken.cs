using System.Globalization;

namespace TaxVision.Subscription.Application.Catalog.Confirmation;

/// <summary>
/// V2-F6: token de una vista previa con caducidad: "{unix de vencimiento}.{hash del estado y del vencimiento}". No es
/// un secreto: prueba que se confirma lo que se vio y deja de valer si el estado cambió o si pasó su tiempo.
/// </summary>
public static class ExpiringPreviewToken
{
    public static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(15);

    public static string Issue(DateTime expiresAtUtc, string state)
    {
        var unix = new DateTimeOffset(DateTime.SpecifyKind(expiresAtUtc, DateTimeKind.Utc)).ToUnixTimeSeconds();
        return $"{unix.ToString(CultureInfo.InvariantCulture)}.{CatalogConfirmation.Token(state, unix)}";
    }

    public static bool TryReadExpiry(string? token, out DateTime expiresAtUtc)
    {
        expiresAtUtc = default;
        var dot = token?.IndexOf('.') ?? -1;
        if (
            dot <= 0
            || !long.TryParse(token![..dot], NumberStyles.None, CultureInfo.InvariantCulture, out var unix)
            || unix > DateTimeOffset.MaxValue.ToUnixTimeSeconds()
        )
            return false;
        expiresAtUtc = DateTimeOffset.FromUnixTimeSeconds(unix).UtcDateTime;
        return true;
    }

    public static bool IsExpired(DateTime expiresAtUtc, DateTime nowUtc) => nowUtc > expiresAtUtc;
}

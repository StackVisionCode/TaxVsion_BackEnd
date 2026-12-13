using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace TaxVision.CloudStorage.Domain.Sharing;

/// <summary>
/// Pase temporal que deja la contraseña correcta: acompaña cada apertura del enlace para que la contraseña
/// viaje una sola vez y nunca en la dirección. Va firmado con el hash de la contraseña (nunca sale del
/// servidor), así que no se guarda nada y solo sirve para ese enlace.
/// </summary>
public static class SharePasswordPass
{
    public static readonly TimeSpan Lifetime = TimeSpan.FromHours(12);

    /// <summary>Null si el enlace no lleva contraseña.</summary>
    public static (string Value, DateTime ExpiresAtUtc)? Issue(ShareLink link, DateTime nowUtc)
    {
        if (link.PasswordHash is not { } passwordHash)
            return null;
        var limit = nowUtc.Add(Lifetime);
        var expiresAt = limit < link.ExpiresAtUtc ? limit : link.ExpiresAtUtc;
        var seconds = new DateTimeOffset(DateTime.SpecifyKind(expiresAt, DateTimeKind.Utc)).ToUnixTimeSeconds();
        return ($"{seconds.ToString(CultureInfo.InvariantCulture)}.{Sign(link.Id, seconds, passwordHash)}", expiresAt);
    }

    public static bool Opens(ShareLink link, string? pass, DateTime nowUtc)
    {
        if (link.PasswordHash is not { } passwordHash)
            return true;
        if (string.IsNullOrWhiteSpace(pass))
            return false;
        var dot = pass.IndexOf('.', StringComparison.Ordinal);
        if (
            dot <= 0
            || !long.TryParse(pass.AsSpan(0, dot), NumberStyles.None, CultureInfo.InvariantCulture, out var seconds)
            || seconds <= new DateTimeOffset(DateTime.SpecifyKind(nowUtc, DateTimeKind.Utc)).ToUnixTimeSeconds()
        )
            return false;
        return CryptographicOperations.FixedTimeEquals(
            Encoding.UTF8.GetBytes(pass[(dot + 1)..]),
            Encoding.UTF8.GetBytes(Sign(link.Id, seconds, passwordHash))
        );
    }

    private static string Sign(Guid shareLinkId, long expiresAtSeconds, string passwordHash) =>
        Convert.ToHexString(
            HMACSHA256.HashData(
                Encoding.UTF8.GetBytes(passwordHash),
                Encoding.UTF8.GetBytes(
                    string.Create(
                        CultureInfo.InvariantCulture,
                        $"share-password-pass:v1:{shareLinkId:N}:{expiresAtSeconds}"
                    )
                )
            )
        );
}

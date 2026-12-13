using BuildingBlocks.Security;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;

namespace TaxVision.Notification.Infrastructure.Persistence;

/// <summary>
/// F3-01: cifra un texto al guardarlo y lo descifra al leerlo. Un valor que no descifra solo se devuelve tal cual
/// si tiene forma de dato viejo en claro (<paramref name="isLegacyPlain"/>); si no, falla: nunca se entrega el
/// cifrado como si fuera el dato (por ejemplo, con una clave equivocada).
/// </summary>
internal sealed class ProtectedTextConverter(ISecretProtector protector, Func<string, bool> isLegacyPlain)
    : ValueConverter<string, string>(
        value => protector.Protect(value),
        stored => Read(protector, isLegacyPlain, stored)
    )
{
    private static string Read(ISecretProtector protector, Func<string, bool> isLegacyPlain, string stored)
    {
        if (protector.TryUnprotect(stored, out var plain, out _))
            return plain;
        if (isLegacyPlain(stored))
            return stored;
        throw new InvalidOperationException("A protected value could not be decrypted with the configured key.");
    }
}

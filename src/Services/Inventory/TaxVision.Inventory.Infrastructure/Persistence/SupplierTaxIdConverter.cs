using System.Globalization;
using BuildingBlocks.Security;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;

namespace TaxVision.Inventory.Infrastructure.Persistence;

/// <summary>
/// F3-01 (D-70): el Tax ID del proveedor se guarda cifrado en una sola columna de texto, con la versión de la clave:
/// <c>rv1:{versión}:{nonce}:{tag}:{cifrado}</c>. Lo que no tiene ese prefijo es un valor viejo en claro.
/// </summary>
internal sealed class SupplierTaxIdConverter(IRotatingSecretProtector protector)
    : ValueConverter<string, string>(value => Write(protector, value), stored => Read(protector, stored))
{
    public const string Prefix = "rv1:";

    public static string VersionPrefix(short version) => Prefix + version.ToString(CultureInfo.InvariantCulture) + ":";

    private static string Write(IRotatingSecretProtector protector, string value)
    {
        var secret = protector.Protect(value);
        return VersionPrefix(secret.KeyVersion)
            + string.Join(
                ':',
                Convert.ToBase64String(secret.Nonce),
                Convert.ToBase64String(secret.Tag),
                Convert.ToBase64String(secret.Ciphertext)
            );
    }

    private static string Read(IRotatingSecretProtector protector, string stored)
    {
        if (!stored.StartsWith(Prefix, StringComparison.Ordinal))
            return stored;
        var parts = stored[Prefix.Length..].Split(':');
        if (parts.Length != 4)
            throw new InvalidOperationException("The stored supplier Tax ID is malformed.");
        // Una clave desconocida falla: nunca se entrega el cifrado como si fuera el dato.
        return protector.Unprotect(
            new RotatingProtectedSecret(
                Convert.FromBase64String(parts[3]),
                Convert.FromBase64String(parts[1]),
                Convert.FromBase64String(parts[2]),
                short.Parse(parts[0], CultureInfo.InvariantCulture)
            )
        );
    }
}

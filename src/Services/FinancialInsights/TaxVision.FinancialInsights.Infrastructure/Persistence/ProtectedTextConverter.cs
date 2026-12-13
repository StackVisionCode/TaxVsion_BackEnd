using BuildingBlocks.Security;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;

namespace TaxVision.FinancialInsights.Infrastructure.Persistence;

/// <summary>
/// IA-08: cifra un texto al guardarlo y lo descifra al leerlo. Lo que no descifra solo se devuelve tal cual si no
/// tiene forma de cifrado (dato viejo en claro); con forma de cifrado falla: nunca se entrega el cifrado como dato.
/// </summary>
internal sealed class ProtectedTextConverter(ISecretProtector protector)
    : ValueConverter<string, string>(value => protector.Protect(value), stored => Read(protector, stored))
{
    // nonce (12) + tag (16): ningún cifrado decodifica a menos bytes.
    private const int MinimumCipherBytes = 28;

    internal static bool LooksEncrypted(string stored)
    {
        var buffer = new byte[stored.Length];
        return Convert.TryFromBase64String(stored, buffer, out var written) && written >= MinimumCipherBytes;
    }

    private static string Read(ISecretProtector protector, string stored)
    {
        if (protector.TryUnprotect(stored, out var plain, out _))
            return plain;
        if (!LooksEncrypted(stored))
            return stored;
        throw new InvalidOperationException("A protected value could not be decrypted with the configured key.");
    }
}

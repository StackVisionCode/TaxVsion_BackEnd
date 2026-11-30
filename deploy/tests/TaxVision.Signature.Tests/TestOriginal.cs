using System.Security.Cryptography;
using TaxVision.Signature.Domain.Requests.ValueObjects;

namespace TaxVision.Signature.Tests;

/// <summary>
/// Original de prueba que devuelven los almacenamientos falsos: el sellado solo sella un original cuyos bytes dan el
/// «Original SHA-256» guardado, así que el hash verificado tiene que ser el de estos bytes.
/// </summary>
public static class TestOriginal
{
    public static byte[] Bytes => [1, 2, 3];

    public static string Sha256Of(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();

    public static DocumentHash Hash => DocumentHash.Create(Sha256Of(Bytes)).Value;
}

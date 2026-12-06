using System.Security.Cryptography;

namespace TaxVision.Codes.Application.Definitions.RotateCodeToken;

/// <summary>Código nuevo <c>{prefijo}-XXXX-XXXX</c>, sin letras ni números que se confunden (0/O, 1/I).</summary>
public static class CodeTokenGenerator
{
    private const string Alphabet = "ABCDEFGHJKLMNPQRSTUVWXYZ23456789";

    public static string Generate(string prefix) => $"{prefix}-{Block()}-{Block()}";

    private static string Block() => RandomNumberGenerator.GetString(Alphabet, 4);
}

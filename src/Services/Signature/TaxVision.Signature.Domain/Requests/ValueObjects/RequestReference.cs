using System.Security.Cryptography;
using BuildingBlocks.Results;

namespace TaxVision.Signature.Domain.Requests.ValueObjects;

/// <summary>
/// ID público y legible de una solicitud (<c>SR-7K3M-9QXA</c>): lo ven el firmante en el correo y el certificado y
/// quien verifica un documento. Aleatorio, sin datos de la oficina ni del cliente, y distinto del id interno.
/// </summary>
public sealed record RequestReference
{
    public const int Length = 12;
    private const string Prefix = "SR-";

    // Base32 de Crockford: sin I, L, O ni U para que no se confundan al dictarlo.
    private const string Alphabet = "0123456789ABCDEFGHJKMNPQRSTVWXYZ";

    public string Value { get; }

    private RequestReference(string value) => Value = value;

    public static RequestReference New()
    {
        var chars = new char[8];
        for (var i = 0; i < chars.Length; i++)
            chars[i] = Alphabet[RandomNumberGenerator.GetInt32(Alphabet.Length)];
        return new RequestReference($"{Prefix}{new string(chars, 0, 4)}-{new string(chars, 4, 4)}");
    }

    public static Result<RequestReference> Create(string? value)
    {
        var normalized = value?.Trim().ToUpperInvariant();
        if (normalized is not { Length: Length } || !normalized.StartsWith(Prefix, StringComparison.Ordinal))
            return Invalid();
        for (var i = Prefix.Length; i < normalized.Length; i++)
        {
            var valid = i == Prefix.Length + 4 ? normalized[i] == '-' : Alphabet.Contains(normalized[i]);
            if (!valid)
                return Invalid();
        }
        return Result.Success(new RequestReference(normalized));
    }

    /// <summary>Solicitudes de antes del ID público: la «Reference» que ya imprimía su certificado.</summary>
    public static string LegacyFor(Guid requestId) => requestId.ToString("N")[..12].ToUpperInvariant();

    public override string ToString() => Value;

    private static Result<RequestReference> Invalid() =>
        Result.Failure<RequestReference>(
            new Error("Signature.Request.ReferenceInvalid", "The request reference is not valid.")
        );
}

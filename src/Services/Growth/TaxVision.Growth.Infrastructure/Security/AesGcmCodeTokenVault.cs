using System.Security.Cryptography;
using System.Text;
using BuildingBlocks.Infrastructure.Security;
using BuildingBlocks.Results;
using BuildingBlocks.Security;
using Microsoft.Extensions.Options;
using TaxVision.Codes.Application.Abstractions;

namespace TaxVision.Growth.Infrastructure.Security;

/// <summary>
/// AES-256-GCM sobre el código normalizado. Usa Growth:Codes:TokenEncryption:Key si está; si no, deriva la clave del
/// pepper de hash con HKDF-SHA256, así producción no necesita un secreto nuevo.
/// </summary>
public sealed class AesGcmCodeTokenVault : ICodeTokenVault
{
    private const int KeySize = 32;
    private const string DerivationInfo = "taxoffix.growth.codes.token-encryption.v1";

    private readonly AesGcmSecretProtector _protector;

    public AesGcmCodeTokenVault(
        IOptions<CodeTokenEncryptionOptions> encryption,
        IOptions<CodeTokenHashingOptions> hashing
    ) => _protector = new AesGcmSecretProtector(ResolveKey(encryption.Value.Key, hashing.Value.Pepper));

    public string Protect(string codeToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(codeToken);
        return _protector.Protect(codeToken.Trim().ToUpperInvariant());
    }

    public Result<string> Reveal(string protectedToken)
    {
        if (_protector.TryUnprotect(protectedToken, out var codeToken, out var failure))
            return Result.Success(codeToken);

        return failure == SecretUnprotectFailure.NoValueStored
            ? Result.Failure<string>(new Error("Codes.TokenVault.NotStored", "No code is stored."))
            : Result.Failure<string>(new Error("Codes.TokenVault.Unreadable", "The stored code cannot be read."));
    }

    private static byte[] ResolveKey(string? configuredKey, string pepper)
    {
        if (!string.IsNullOrWhiteSpace(configuredKey))
        {
            var key = Convert.FromBase64String(configuredKey);
            return key.Length == KeySize
                ? key
                : throw new InvalidOperationException(
                    $"{CodeTokenEncryptionOptions.SectionName}:Key must be exactly {KeySize} bytes (base64)."
                );
        }

        var pepperBytes = Encoding.UTF8.GetBytes(pepper ?? string.Empty);
        if (pepperBytes.Length < KeySize)
            throw new InvalidOperationException("The Codes token hashing pepper must contain at least 32 bytes.");

        return HKDF.DeriveKey(
            HashAlgorithmName.SHA256,
            pepperBytes,
            KeySize,
            salt: [],
            info: Encoding.UTF8.GetBytes(DerivationInfo)
        );
    }
}

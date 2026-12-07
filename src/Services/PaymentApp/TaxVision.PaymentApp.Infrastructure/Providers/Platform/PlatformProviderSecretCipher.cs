using BuildingBlocks.Infrastructure.Security;
using BuildingBlocks.Security;
using Microsoft.Extensions.Options;
using TaxVision.PaymentApp.Application.Abstractions.Payments;

namespace TaxVision.PaymentApp.Infrastructure.Providers.Platform;

/// <summary>
/// AES-256-GCM con versión de llave (sección <c>Encryption</c>). Sin <c>Encryption:MasterKey</c> no cifra ni descifra:
/// la consola avisa y los cobros siguen con las variables de entorno.
/// </summary>
public sealed class PlatformProviderSecretCipher : IPlatformProviderSecretCipher
{
    private const string Prefix = "v";
    private readonly IRotatingSecretProtector? _protector;

    public PlatformProviderSecretCipher(IOptions<RotatingSecretProtectionOptions> options)
    {
        if (!string.IsNullOrWhiteSpace(options.Value.MasterKey))
            _protector = new AesGcmRotatingSecretProtector(options);
    }

    public bool IsAvailable => _protector is not null;

    public string Protect(string plaintext)
    {
        var protector =
            _protector ?? throw new InvalidOperationException("Provider secrets can't be encrypted without a key.");
        var secret = protector.Protect(plaintext);
        return string.Join(
            '.',
            Prefix + secret.KeyVersion,
            Convert.ToBase64String(secret.Nonce),
            Convert.ToBase64String(secret.Tag),
            Convert.ToBase64String(secret.Ciphertext)
        );
    }

    public bool TryUnprotect(string stored, out string plaintext)
    {
        plaintext = string.Empty;
        if (_protector is null)
            return false;

        var parts = stored.Split('.');
        if (parts.Length != 4 || !parts[0].StartsWith(Prefix, StringComparison.Ordinal))
            return false;

        try
        {
            var secret = new RotatingProtectedSecret(
                Convert.FromBase64String(parts[3]),
                Convert.FromBase64String(parts[1]),
                Convert.FromBase64String(parts[2]),
                short.Parse(parts[0][Prefix.Length..], System.Globalization.CultureInfo.InvariantCulture)
            );
            plaintext = _protector.Unprotect(secret);
            return true;
        }
        catch (Exception ex)
            when (ex
                    is FormatException
                        or OverflowException
                        or System.Security.Cryptography.CryptographicException
                        or InvalidOperationException
            )
        {
            return false;
        }
    }
}

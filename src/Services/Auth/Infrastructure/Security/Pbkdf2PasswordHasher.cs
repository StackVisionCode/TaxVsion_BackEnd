using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Cryptography.KeyDerivation;
using TaxVision.Auth.Application.Abstractions;

namespace TaxVision.Auth.Infrastructure.Security;

/// <summary>
/// PBKDF2-SHA256. Los hashes nuevos se hacen sobre la forma NFKC (03 §10); para no dejar afuera a los viejos, la
/// verificación prueba la forma NFKC y, si difiere, también el texto tal como llega.
/// Formato nuevo <c>v2.{iteraciones}.{sal}.{hash}</c> (600 000, OWASP); el viejo <c>{sal}.{hash}</c> es de 100 000
/// y se rehace al entrar.
/// </summary>
public sealed class Pbkdf2PasswordHasher : IPasswordHasher
{
    private const int SaltSize = 16;
    private const int KeySize = 32;
    private const int Iterations = 600_000;
    private const int LegacyIterations = 100_000;
    private const string Version = "v2";

    public string Hash(string password)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(password);

        var salt = RandomNumberGenerator.GetBytes(SaltSize);
        var hash = KeyDerivation.Pbkdf2(
            password.Normalize(NormalizationForm.FormKC),
            salt,
            KeyDerivationPrf.HMACSHA256,
            Iterations,
            KeySize
        );

        return $"{Version}.{Iterations}.{Convert.ToBase64String(salt)}.{Convert.ToBase64String(hash)}";
    }

    public bool NeedsRehash(string hash) => !hash.StartsWith($"{Version}.{Iterations}.", StringComparison.Ordinal);

    public bool Verify(string password, string hash)
    {
        if (string.IsNullOrEmpty(password) || string.IsNullOrEmpty(hash))
            return false;

        var normalized = password.Normalize(NormalizationForm.FormKC);
        return Matches(normalized, hash) || (normalized != password && Matches(password, hash));
    }

    private static bool Matches(string password, string hash)
    {
        try
        {
            var parts = hash.Split('.');
            int iterations;
            if (parts.Length == 4 && parts[0] == Version && int.TryParse(parts[1], out var stored) && stored > 0)
            {
                iterations = stored;
                parts = parts[2..];
            }
            else if (parts.Length == 2)
                iterations = LegacyIterations;
            else
                return false;

            var salt = Convert.FromBase64String(parts[0]);
            var expected = Convert.FromBase64String(parts[1]);
            if (salt.Length != SaltSize || expected.Length != KeySize)
                return false;

            var actual = KeyDerivation.Pbkdf2(password, salt, KeyDerivationPrf.HMACSHA256, iterations, KeySize);

            return CryptographicOperations.FixedTimeEquals(actual, expected);
        }
        catch (FormatException)
        {
            return false;
        }
    }
}

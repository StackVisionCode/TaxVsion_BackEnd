using System.Security.Cryptography;
using System.Text;

namespace TaxVision.CloudStorage.Domain.Sharing;

/// <summary>
/// SP-06: código de 6 dígitos y pase temporal del destinatario externo. En la base solo quedan
/// los hashes; el código atado al enlace y al correo no sirve copiado a otro.
/// </summary>
public static class ShareRecipientSecret
{
    public static readonly TimeSpan CodeLifetime = TimeSpan.FromMinutes(10);
    public static readonly TimeSpan ResendCooldown = TimeSpan.FromSeconds(30);
    public static readonly TimeSpan BlockDuration = TimeSpan.FromMinutes(30);
    public static readonly TimeSpan GrantLifetime = TimeSpan.FromHours(12);
    public const int MaxAttempts = 5;

    public static string NewCode() => RandomNumberGenerator.GetInt32(0, 1_000_000).ToString("D6");

    public static string HashCode(Guid shareLinkId, string email, string code) =>
        Hex($"{shareLinkId:N}:{email.Trim().ToLowerInvariant()}:{code.Trim()}");

    public static string NewGrant()
    {
        Span<byte> bytes = stackalloc byte[32];
        RandomNumberGenerator.Fill(bytes);
        return Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
    }

    public static string HashGrant(string grant) => Hex(grant.Trim());

    internal static bool SameHash(string? stored, string candidate) =>
        stored is not null
        && CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(stored), Encoding.ASCII.GetBytes(candidate));

    private static string Hex(string value) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value)));
}

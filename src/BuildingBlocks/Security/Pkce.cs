using System.Security.Cryptography;
using System.Text;

namespace BuildingBlocks.Security;

/// <summary>PKCE (RFC 7636) para los flujos OAuth: el código robado no sirve sin el verificador que guarda el servidor.</summary>
public static class Pkce
{
    public const string ChallengeMethod = "S256";

    /// <summary>32 bytes aleatorios en base64url: 43 caracteres.</summary>
    public static string CreateVerifier() => Base64Url(RandomNumberGenerator.GetBytes(32));

    public static string ChallengeFor(string verifier) => Base64Url(SHA256.HashData(Encoding.ASCII.GetBytes(verifier)));

    private static string Base64Url(byte[] bytes) =>
        Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
}

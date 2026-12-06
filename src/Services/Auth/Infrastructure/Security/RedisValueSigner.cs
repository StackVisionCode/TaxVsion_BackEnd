using System.Security.Cryptography;
using System.Text;
using Microsoft.IdentityModel.Tokens;

namespace TaxVision.Auth.Infrastructure.Security;

/// <summary>
/// Firma HMAC de los vales que Auth guarda en Redis: quien escriba en Redis sin la clave no fabrica un vale válido.
/// La firma cubre la clave Redis, así un vale no se puede mover de una clave a otra.
/// </summary>
public sealed class RedisValueSigner
{
    private const string Purpose = "taxoffix-redis-values-v1";
    private readonly byte[] _key;

    public RedisValueSigner(SigningKeyProvider keys)
        : this(keys.DeriveKey(Purpose)) { }

    public RedisValueSigner(byte[] key) => _key = key;

    public string Sign(string redisKey, string value) => $"{Base64UrlEncoder.Encode(Mac(redisKey, value))}.{value}";

    /// <summary>Devuelve el valor si la firma es válida; si no, null (vale falso o viejo sin firma).</summary>
    public string? Verify(string redisKey, string? stored)
    {
        if (string.IsNullOrEmpty(stored))
            return null;
        var dot = stored.IndexOf('.');
        if (dot <= 0)
            return null;

        byte[] given;
        try
        {
            given = Base64UrlEncoder.DecodeBytes(stored[..dot]);
        }
        catch (FormatException)
        {
            return null;
        }

        var value = stored[(dot + 1)..];
        return CryptographicOperations.FixedTimeEquals(given, Mac(redisKey, value)) ? value : null;
    }

    private byte[] Mac(string redisKey, string value) =>
        HMACSHA256.HashData(_key, Encoding.UTF8.GetBytes($"{redisKey}\n{value}"));
}

using System.Security.Cryptography;
using System.Text;
using BuildingBlocks.Infrastructure.RateLimiting;
using StackExchange.Redis;
using TaxVision.Auth.Application.Abstractions;

namespace TaxVision.Auth.Infrastructure.Security;

/// <summary>
/// SP-27: fallos de login que encienden el reto, por cuenta (email hasheado, sin PII) y por IP. Ventana fija de 15
/// min. Separado del throttle que bloquea: este solo pide el reto.
/// </summary>
public sealed class RedisBotChallengeFailureCounter(IConnectionMultiplexer redis, IRateCounter rateCounter)
    : IBotChallengeFailureCounter
{
    public static readonly TimeSpan Window = TimeSpan.FromMinutes(15);

    public async Task<bool> ReachedAsync(string email, string? ipAddress, int threshold, CancellationToken ct)
    {
        var db = redis.GetDatabase();
        if ((long)await db.StringGetAsync(AccountKey(email).Value) >= threshold)
            return true;
        return !string.IsNullOrWhiteSpace(ipAddress)
            && (long)await db.StringGetAsync(IpKey(ipAddress).Value) >= threshold;
    }

    public async Task RegisterAsync(string email, string? ipAddress, CancellationToken ct)
    {
        await rateCounter.IncrementAndGetAsync(AccountKey(email), Window, ct);
        if (!string.IsNullOrWhiteSpace(ipAddress))
            await rateCounter.IncrementAndGetAsync(IpKey(ipAddress), Window, ct);
    }

    public Task ResetAccountAsync(string email, CancellationToken ct) =>
        redis.GetDatabase().KeyDeleteAsync(AccountKey(email).Value);

    private static RateCounterKey AccountKey(string email) =>
        RateCounterKey.From(
            $"auth:captcha:acct:{Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(email.Trim().ToLowerInvariant())))}"
        );

    private static RateCounterKey IpKey(string ipAddress) => RateCounterKey.From($"auth:captcha:ip:{ipAddress}");
}

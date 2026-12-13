using System.Text;
using StackExchange.Redis;
using TaxVision.Auth.Application.Abstractions;

namespace TaxVision.Auth.Infrastructure.Security;

/// <summary>
/// PB-08: archivo de "Download my data" en Redis con TTL corto. La clave lleva el usuario: otro usuario con el mismo
/// enlace no lo encuentra. Firmado como los vales de handoff.
/// </summary>
public sealed class RedisStaffDataExportStore(IConnectionMultiplexer redis, RedisValueSigner signer)
    : IStaffDataExportStore
{
    public async Task<Guid> SaveAsync(Guid userId, byte[] content, TimeSpan ttl, CancellationToken ct)
    {
        var token = Guid.NewGuid();
        var key = Key(userId, token);
        await redis.GetDatabase().StringSetAsync(key, signer.Sign(key, Encoding.UTF8.GetString(content)), ttl);
        return token;
    }

    public async Task<byte[]?> GetAsync(Guid userId, Guid token, CancellationToken ct)
    {
        var key = Key(userId, token);
        var value = signer.Verify(key, (await redis.GetDatabase().StringGetAsync(key)).ToString());
        return value is null ? null : Encoding.UTF8.GetBytes(value);
    }

    private static string Key(Guid userId, Guid token) => $"auth:data-export:{userId:N}:{token:N}";
}

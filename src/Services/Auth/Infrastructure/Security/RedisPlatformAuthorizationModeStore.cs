using System.Text.Json;
using StackExchange.Redis;
using TaxVision.Auth.Application.Abstractions;

namespace TaxVision.Auth.Infrastructure.Security;

/// <summary>
/// Copia del modo de autorización que lee la flota: clave <see cref="DefaultKey"/>, JSON con versión, sin vencimiento.
/// La comparación de versión y la escritura van en un solo script: dos escrituras a la vez no se pisan.
/// </summary>
public sealed class RedisPlatformAuthorizationModeStore(
    IConnectionMultiplexer redis,
    string key = RedisPlatformAuthorizationModeStore.DefaultKey
) : IPlatformAuthorizationModeStore
{
    public const string DefaultKey = "authz:platform-mode";

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    // Escribe solo si no hay valor o si la versión nueva es mayor.
    private const string WriteIfNewerScript = """
        local current = redis.call('GET', KEYS[1])
        if current then
            local ok, decoded = pcall(cjson.decode, current)
            if ok and decoded['version'] and tonumber(decoded['version']) >= tonumber(ARGV[1]) then
                return 0
            end
        end
        redis.call('SET', KEYS[1], ARGV[2])
        return 1
        """;

    public async Task<bool> WriteIfNewerAsync(PlatformAuthorizationModeSnapshot snapshot, CancellationToken ct)
    {
        var written = await redis
            .GetDatabase()
            .ScriptEvaluateAsync(
                WriteIfNewerScript,
                [new RedisKey(key)],
                [snapshot.Version, JsonSerializer.Serialize(snapshot, Json)]
            );
        return (long)written == 1;
    }

    public async Task<PlatformAuthorizationModeSnapshot?> ReadAsync(CancellationToken ct)
    {
        var value = await redis.GetDatabase().StringGetAsync(key);
        return value.IsNullOrEmpty
            ? null
            : JsonSerializer.Deserialize<PlatformAuthorizationModeSnapshot>((string)value!, Json);
    }
}

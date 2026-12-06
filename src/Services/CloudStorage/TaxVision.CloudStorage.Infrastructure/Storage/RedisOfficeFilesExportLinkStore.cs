using System.Text.Json;
using StackExchange.Redis;
using TaxVision.CloudStorage.Application.Exports;

namespace TaxVision.CloudStorage.Infrastructure.Storage;

/// <summary>
/// Enlaces de descarga del ZIP de la oficina en Redis: <c>SET</c> con TTL y <c>GETDEL</c> atómico al canjear (un solo
/// uso). La clave es el hash del token, así que Redis nunca guarda un token usable.
/// </summary>
public sealed class RedisOfficeFilesExportLinkStore(IConnectionMultiplexer redis) : IOfficeFilesExportLinkStore
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public Task SaveAsync(string tokenHash, OfficeFilesExportTicket ticket, TimeSpan lifetime, CancellationToken ct) =>
        redis.GetDatabase().StringSetAsync(Key(tokenHash), JsonSerializer.Serialize(ticket, Json), lifetime);

    public async Task<OfficeFilesExportTicket?> RedeemAsync(string tokenHash, CancellationToken ct)
    {
        var value = await redis.GetDatabase().StringGetDeleteAsync(Key(tokenHash));
        return value.IsNullOrEmpty ? null : JsonSerializer.Deserialize<OfficeFilesExportTicket>(value.ToString(), Json);
    }

    private static string Key(string tokenHash) => $"cloudstorage:office-export-link:{tokenHash}";
}

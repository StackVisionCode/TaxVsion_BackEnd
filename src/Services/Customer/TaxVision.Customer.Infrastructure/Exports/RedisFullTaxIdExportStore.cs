using System.Text.Json;
using StackExchange.Redis;
using TaxVision.Customer.Application.Abstractions;

namespace TaxVision.Customer.Infrastructure.Exports;

/// <summary>
/// CP-08: el ZIP cifrado vive en Redis con vencimiento, así desaparece solo a las 24 horas. La clave es el hash del
/// token y la contraseña no se guarda: con lo que hay en Redis no se abre el archivo.
/// </summary>
public sealed class RedisFullTaxIdExportStore(IConnectionMultiplexer redis) : IFullTaxIdExportStore
{
    public Task SaveAsync(string tokenHash, FullTaxIdExportFile file, TimeSpan lifetime, CancellationToken ct) =>
        redis.GetDatabase().StringSetAsync(Key(tokenHash), JsonSerializer.SerializeToUtf8Bytes(file), lifetime);

    public async Task<FullTaxIdExportFile?> FindAsync(string tokenHash, CancellationToken ct)
    {
        var value = await redis.GetDatabase().StringGetAsync(Key(tokenHash));
        return value.IsNullOrEmpty ? null : JsonSerializer.Deserialize<FullTaxIdExportFile>((byte[])value!);
    }

    private static string Key(string tokenHash) => $"customer:full-tax-id-export:{tokenHash}";
}

using System.Globalization;
using StackExchange.Redis;

namespace BuildingBlocks.Infrastructure.Security;

/// <summary>Cubos de un minuto en Redis: un hash por minuto con "oficina:usuario" → cantidad.</summary>
public static class AccessDenialBuckets
{
    public const string KeyPrefix = "security:access-denied:";

    /// <summary>Cuánto vive cada cubo: el doble de la ventana más larga que acepta Auth (60 min).</summary>
    public static readonly TimeSpan BucketLifetime = TimeSpan.FromHours(2);

    public static string KeyFor(DateTime utc) => KeyPrefix + utc.ToString("yyyyMMddHHmm", CultureInfo.InvariantCulture);

    public static IReadOnlyList<string> KeysBetween(DateTime fromUtc, DateTime toUtc)
    {
        var keys = new List<string>();
        var minute = new DateTime(fromUtc.Ticks - fromUtc.Ticks % TimeSpan.TicksPerMinute, DateTimeKind.Utc);
        for (; minute <= toUtc; minute = minute.AddMinutes(1))
            keys.Add(KeyFor(minute));
        return keys;
    }

    public static string Field(Guid tenantId, Guid userId) => $"{tenantId:N}:{userId:N}";

    public static bool TryParseField(string field, out (Guid TenantId, Guid UserId) parsed)
    {
        parsed = default;
        var parts = field.Split(':');
        if (
            parts.Length != 2
            || !Guid.TryParseExact(parts[0], "N", out var tenantId)
            || !Guid.TryParseExact(parts[1], "N", out var userId)
        )
            return false;

        parsed = (tenantId, userId);
        return true;
    }

    /// <summary>Suma los cubos del rango por oficina y usuario. Sin Redis devuelve vacío.</summary>
    public static async Task<IReadOnlyDictionary<(Guid TenantId, Guid UserId), int>> ReadAsync(
        IDatabase redis,
        DateTime fromUtc,
        DateTime toUtc
    )
    {
        var totals = new Dictionary<(Guid TenantId, Guid UserId), int>();
        foreach (var key in KeysBetween(fromUtc, toUtc))
        foreach (var entry in await redis.HashGetAllAsync(key))
        {
            if (!TryParseField(entry.Name.ToString(), out var subject) || !entry.Value.TryParse(out int count))
                continue;
            totals[subject] = totals.GetValueOrDefault(subject) + count;
        }

        return totals;
    }
}

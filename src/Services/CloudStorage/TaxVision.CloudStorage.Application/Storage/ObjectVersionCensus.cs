using System.Globalization;

namespace TaxVision.CloudStorage.Application.Storage;

/// <summary>Una versión guardada en MinIO, sin su clave (la clave va aparte).</summary>
public sealed record StoredObjectVersion(bool IsLatest, long Size, DateTime? LastModifiedUtc);

/// <summary>Lo que la regla de 30 días borraría en una oficina (<c>TenantId</c> null = claves fuera de <c>tenants/</c>).</summary>
public sealed record OfficeVersionCount(
    Guid? TenantId,
    int OldVersions,
    long OldVersionBytes,
    int DeletedObjectVersions,
    long DeletedObjectBytes
);

/// <summary>
/// D-51 (F2-01): conteo en simulación, por oficina, de las versiones que la regla del bucket borraría. Solo cuenta.
/// Una versión vieja cuenta si la reemplazó otra hace más de 30 días. Una clave sin versión actual es un archivo
/// borrado cuyas versiones siguen en MinIO: se cuenta aparte, sin edad (los marcadores de borrado no llegan aquí).
/// </summary>
public sealed class ObjectVersionCensus(DateTime nowUtc)
{
    public static readonly TimeSpan NoncurrentAge = TimeSpan.FromDays(30);
    private const string TenantPrefix = "tenants/";

    private readonly Dictionary<Guid, OfficeVersionCount> _offices = [];
    private OfficeVersionCount _outside = new(null, 0, 0, 0, 0);

    public IReadOnlyList<OfficeVersionCount> Offices =>
        [
            .. _offices.Values.Where(HasSomething).OrderByDescending(o => o.OldVersionBytes + o.DeletedObjectBytes),
            .. new[] { _outside }.Where(HasSomething),
        ];

    /// <summary>Todas las versiones de una clave, en cualquier orden.</summary>
    public void AddKey(string key, IReadOnlyList<StoredObjectVersion> versions)
    {
        var count = Current(key);
        if (!versions.Any(v => v.IsLatest))
        {
            Set(
                key,
                count with
                {
                    DeletedObjectVersions = count.DeletedObjectVersions + versions.Count,
                    DeletedObjectBytes = count.DeletedObjectBytes + versions.Sum(v => v.Size),
                }
            );
            return;
        }

        // Cada versión vieja quedó vieja cuando se guardó la siguiente más nueva.
        var newestFirst = versions.OrderByDescending(v => v.IsLatest).ThenByDescending(v => v.LastModifiedUtc).ToList();
        for (var i = 1; i < newestFirst.Count; i++)
        {
            var replacedAt = newestFirst[i - 1].LastModifiedUtc;
            if (replacedAt is null || nowUtc - replacedAt.Value <= NoncurrentAge)
                continue;
            count = count with
            {
                OldVersions = count.OldVersions + 1,
                OldVersionBytes = count.OldVersionBytes + newestFirst[i].Size,
            };
        }
        Set(key, count);
    }

    private OfficeVersionCount Current(string key) =>
        TenantOf(key) is { } tenantId
            ? _offices.GetValueOrDefault(tenantId) ?? new OfficeVersionCount(tenantId, 0, 0, 0, 0)
            : _outside;

    private void Set(string key, OfficeVersionCount count)
    {
        if (count.TenantId is { } tenantId)
            _offices[tenantId] = count;
        else
            _outside = count;
    }

    private static Guid? TenantOf(string key)
    {
        if (!key.StartsWith(TenantPrefix, StringComparison.Ordinal))
            return null;
        var end = key.IndexOf('/', TenantPrefix.Length);
        var segment = end < 0 ? key[TenantPrefix.Length..] : key[TenantPrefix.Length..end];
        return
            Guid.TryParseExact(segment, "N", out var id) || Guid.TryParse(segment, CultureInfo.InvariantCulture, out id)
            ? id
            : null;
    }

    private static bool HasSomething(OfficeVersionCount count) =>
        count.OldVersions > 0 || count.DeletedObjectVersions > 0;
}

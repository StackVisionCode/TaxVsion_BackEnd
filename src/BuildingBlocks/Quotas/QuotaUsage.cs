namespace BuildingBlocks.Quotas;

/// <summary>
/// Contador de una clave en un período. <see cref="Sequence"/> sube con cada cambio: es la secuencia del evento de
/// resumen de uso. <see cref="UpdatedAtUtc"/> null = el período no tiene fila todavía.
/// </summary>
public sealed record QuotaUsage(
    Guid TenantId,
    string Key,
    string PeriodKey,
    long Used,
    long Reserved,
    long Sequence,
    DateTime? UpdatedAtUtc
)
{
    public long Consumed => Used + Reserved;

    /// <summary>Lo que queda bajo <paramref name="limit"/>; null si es ilimitado.</summary>
    public long? Remaining(long? limit) => limit is { } max ? Math.Max(0, max - Consumed) : null;

    public static QuotaUsage Empty(Guid tenantId, string key, string periodKey) =>
        new(tenantId, key, periodKey, 0, 0, 0, null);
}

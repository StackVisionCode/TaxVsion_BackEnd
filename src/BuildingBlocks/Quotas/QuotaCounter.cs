namespace BuildingBlocks.Quotas;

/// <summary>
/// Fila del libro: lo usado y lo reservado de una clave por oficina y período. El límite no se guarda: llega en
/// cada reserva. Solo la escribe <see cref="QuotaLedger"/> con sentencias condicionales.
/// </summary>
public sealed class QuotaCounter
{
    private QuotaCounter() { }

    public Guid TenantId { get; private set; }
    public string Key { get; private set; } = string.Empty;
    public string PeriodKey { get; private set; } = string.Empty;
    public long Used { get; private set; }
    public long Reserved { get; private set; }

    /// <summary>Sube con cada cambio: secuencia del resumen de uso.</summary>
    public long Sequence { get; private set; }

    public DateTime UpdatedAtUtc { get; private set; }

    internal QuotaUsage ToUsage() => new(TenantId, Key, PeriodKey, Used, Reserved, Sequence, UpdatedAtUtc);
}

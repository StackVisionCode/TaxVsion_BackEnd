using BuildingBlocks.Domain;
using BuildingBlocks.Results;

namespace TaxVision.Subscription.Domain.Usage;

/// <summary>
/// Modelo de lectura (no agregado): el último consumo conocido de una clave por oficina y período, tal como lo
/// publica su servicio dueño. Solo sirve para mostrarlo; nunca para hacer cumplir un límite.
/// </summary>
public sealed class TenantUsageSummary : TenantEntity
{
    private TenantUsageSummary() { }

    public string Key { get; private set; } = string.Empty;
    public string PeriodKey { get; private set; } = string.Empty;
    public DateTime PeriodStartUtc { get; private set; }
    public DateTime? PeriodEndUtc { get; private set; }
    public long Used { get; private set; }
    public long Reserved { get; private set; }
    public long Sequence { get; private set; }
    public DateTime MeasuredAtUtc { get; private set; }

    public static Result<TenantUsageSummary> Create(Guid tenantId, TenantUsageReading reading)
    {
        if (tenantId == Guid.Empty)
            return Result.Failure<TenantUsageSummary>(new Error("TenantUsage.InvalidTenant", "TenantId is required."));

        var summary = new TenantUsageSummary
        {
            Id = Guid.NewGuid(),
            Key = reading.Key,
            PeriodKey = reading.PeriodKey,
        };
        summary.SetTenant(tenantId);
        summary.Take(reading);
        return Result.Success(summary);
    }

    /// <summary>Aplica la lectura si es más nueva. Una secuencia menor o igual llegó tarde o repetida: se descarta.</summary>
    public bool ApplyIfNewer(TenantUsageReading reading)
    {
        if (reading.Sequence <= Sequence)
            return false;
        Take(reading);
        return true;
    }

    public bool IsCurrentAt(DateTime nowUtc) =>
        PeriodStartUtc <= nowUtc && (PeriodEndUtc is not { } end || nowUtc < end);

    private void Take(TenantUsageReading reading)
    {
        PeriodStartUtc = reading.PeriodStartUtc;
        PeriodEndUtc = reading.PeriodEndUtc;
        Used = reading.Used;
        Reserved = reading.Reserved;
        Sequence = reading.Sequence;
        MeasuredAtUtc = reading.MeasuredAtUtc;
    }
}

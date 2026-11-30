using System.Collections.Concurrent;

namespace TaxVision.Campaigns.Application.FreeChannels;

/// <summary>
/// Regula el resumen de uso: como mucho uno cada 5 minutos por oficina y clave, salvo al cruzar un umbral o cambiar
/// de período. Lo que no sale enseguida se publica en una puesta al día programada (una por clave). En memoria de la
/// instancia: con varias réplicas puede salir uno por réplica, y el consumidor descarta lo repetido por secuencia.
/// </summary>
public sealed class FreeChannelUsageThrottle(TimeProvider clock)
{
    public static readonly TimeSpan Interval = TimeSpan.FromMinutes(5);

    private readonly ConcurrentDictionary<(Guid TenantId, string Key), Slot> _slots = new();

    /// <summary>Si sale ya; si sale, lo marca como publicado.</summary>
    public bool TryPublishNow(Guid tenantId, string key, string periodKey, bool crossedThreshold)
    {
        var now = clock.GetUtcNow().UtcDateTime;
        var slot = _slots.GetOrAdd((tenantId, key), _ => new Slot());
        lock (slot)
        {
            var throttled = slot.PeriodKey == periodKey && now - slot.PublishedAtUtc < Interval;
            if (throttled && !crossedThreshold)
                return false;
            slot.PeriodKey = periodKey;
            slot.PublishedAtUtc = now;
            return true;
        }
    }

    /// <summary>Cuándo publicar lo pendiente; null si ya hay una puesta al día programada.</summary>
    public DateTime? ScheduleCatchUp(Guid tenantId, string key)
    {
        var slot = _slots.GetOrAdd((tenantId, key), _ => new Slot());
        lock (slot)
        {
            if (slot.CatchUpAtUtc is not null)
                return null;
            slot.CatchUpAtUtc = slot.PublishedAtUtc + Interval;
            return slot.CatchUpAtUtc;
        }
    }

    /// <summary>La puesta al día salió.</summary>
    public void MarkPublished(Guid tenantId, string key, string periodKey)
    {
        var slot = _slots.GetOrAdd((tenantId, key), _ => new Slot());
        lock (slot)
        {
            slot.PeriodKey = periodKey;
            slot.PublishedAtUtc = clock.GetUtcNow().UtcDateTime;
            slot.CatchUpAtUtc = null;
        }
    }

    private sealed class Slot
    {
        public string? PeriodKey { get; set; }
        public DateTime PublishedAtUtc { get; set; }
        public DateTime? CatchUpAtUtc { get; set; }
    }
}

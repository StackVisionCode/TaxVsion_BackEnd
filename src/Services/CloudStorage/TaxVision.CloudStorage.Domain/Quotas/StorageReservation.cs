using BuildingBlocks.Domain;

namespace TaxVision.CloudStorage.Domain.Quotas;

/// <summary>
/// Espacio apartado para los archivos que una operación larga (una firma) va a producir. Su parte sin usar ya está
/// sumada en <see cref="TenantStorageLimit.ReservedBytes"/>. El <c>Id</c> lo elige quien reserva: repetir no duplica.
/// Nace provisional y vence en minutos; se confirma cuando la operación empieza y entonces dura como mucho
/// <see cref="MaxLifetime"/>.
/// </summary>
public sealed class StorageReservation : TenantEntity
{
    public static readonly TimeSpan ProvisionalLifetime = TimeSpan.FromMinutes(30);
    public static readonly TimeSpan MaxLifetime = TimeSpan.FromDays(90);

    private StorageReservation() { }

    public string RequestingService { get; private set; } = string.Empty;
    public long EstimatedBytes { get; private set; }
    public long ConsumedBytes { get; private set; }
    public bool IsActive { get; private set; }
    public DateTime CreatedAtUtc { get; private set; }
    public DateTime ExpiresAtUtc { get; private set; }
    public DateTime? ClosedAtUtc { get; private set; }
    public byte[] RowVersion { get; private set; } = [];

    /// <summary>Lo que sigue apartado.</summary>
    public long RemainingBytes => IsActive ? Math.Max(0, EstimatedBytes - ConsumedBytes) : 0;

    public static StorageReservation Open(Guid tenantId, Guid id, string requestingService, long bytes, DateTime nowUtc)
    {
        var reservation = new StorageReservation { Id = id, RequestingService = requestingService };
        reservation.SetTenant(tenantId);
        reservation.Reopen(bytes, nowUtc);
        return reservation;
    }

    /// <summary>La operación vuelve a empezar (se canceló y se envía otra vez): cuenta desde cero.</summary>
    public void Reopen(long bytes, DateTime nowUtc)
    {
        EstimatedBytes = bytes;
        ConsumedBytes = 0;
        IsActive = true;
        CreatedAtUtc = nowUtc;
        ExpiresAtUtc = nowUtc + ProvisionalLifetime;
        ClosedAtUtc = null;
    }

    /// <summary>Cambia la estimación de una reserva viva. Nunca por debajo de lo ya usado.</summary>
    public void Resize(long bytes) => EstimatedBytes = Math.Max(bytes, ConsumedBytes);

    public void Confirm()
    {
        if (IsActive)
            ExpiresAtUtc = CreatedAtUtc + MaxLifetime;
    }

    /// <summary>Un archivo final usa su parte y devuelve cuánto salió de la reserva.</summary>
    public long Take(long bytes)
    {
        var taken = Math.Min(bytes, RemainingBytes);
        ConsumedBytes += taken;
        return taken;
    }

    public void GiveBack(long bytes) => ConsumedBytes = Math.Max(0, ConsumedBytes - bytes);

    /// <summary>Cierra la reserva y devuelve lo que quedaba apartado. Cerrarla otra vez devuelve cero.</summary>
    public long Close(DateTime nowUtc)
    {
        var remaining = RemainingBytes;
        if (IsActive)
        {
            IsActive = false;
            ClosedAtUtc = nowUtc;
        }
        return remaining;
    }
}

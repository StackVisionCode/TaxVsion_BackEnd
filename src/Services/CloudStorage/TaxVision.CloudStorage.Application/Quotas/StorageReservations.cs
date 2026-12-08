using BuildingBlocks.Messaging.CloudStorageIntegrationEvents;
using BuildingBlocks.Persistence;
using BuildingBlocks.Results;
using TaxVision.CloudStorage.Application.Abstractions;
using TaxVision.CloudStorage.Domain.Quotas;

namespace TaxVision.CloudStorage.Application.Quotas;

public interface IStorageReservationRepository
{
    void Add(StorageReservation reservation);
    Task<StorageReservation?> GetAsync(Guid tenantId, Guid id, CancellationToken ct);

    /// <summary>Lo apartado y sin usar de la oficina: reservas vivas más lo que guardan sus archivos en espera.</summary>
    Task<long> SumReservedAsync(Guid tenantId, CancellationToken ct);

    /// <summary>Las vivas que ya vencieron (todas las oficinas).</summary>
    Task<IReadOnlyList<StorageReservationRef>> ListExpiredAsync(DateTime nowUtc, int take, CancellationToken ct);
}

public sealed record StorageReservationRef(Guid TenantId, Guid ReservationId);

/// <summary>
/// Aparta espacio para una operación, o ajusta lo que ya apartó. Nace provisional: se confirma con
/// <see cref="StorageReservationConfirmedIntegrationEvent"/>.
/// </summary>
public sealed record ReserveStorageCommand(Guid TenantId, Guid ReservationId, string RequestingService, long Bytes);

/// <param name="Granted">false: no cabe y no se apartó nada nuevo.</param>
/// <param name="MissingBytes">Cuánto falta para que quepa.</param>
public sealed record ReserveStorageResponse(bool Granted, long MissingBytes, bool IsSuspended);

public static class ReserveStorageHandler
{
    public static readonly Error InvalidSize = new(
        "StorageReservation.InvalidSize",
        "The space to reserve must be greater than zero."
    );

    public static async Task<Result<ReserveStorageResponse>> Handle(
        ReserveStorageCommand command,
        IStorageLimitRepository limits,
        IStorageReservationRepository reservations,
        ISystemClock clock,
        IUnitOfWork unitOfWork,
        CancellationToken ct
    )
    {
        if (command.Bytes <= 0)
            return Result.Failure<ReserveStorageResponse>(InvalidSize);

        // Con candado: dos envíos a la vez no pueden quedarse con el mismo espacio.
        var limit = await limits.GetForUpdateAsync(command.TenantId, ct);
        if (limit is null)
            return Result.Failure<ReserveStorageResponse>(QuotaErrors.NotProvisioned);
        if (limit.IsSuspended)
            return Result.Success(new ReserveStorageResponse(false, 0, true));

        var reservation = await reservations.GetAsync(command.TenantId, command.ReservationId, ct);
        var active = reservation is { IsActive: true };
        var current = active ? reservation!.EstimatedBytes : 0;
        var target = active ? Math.Max(command.Bytes, reservation!.ConsumedBytes) : command.Bytes;
        var extra = target - current;
        if (extra > 0)
        {
            if (limit.Reserve(extra).IsFailure)
                return Result.Success(new ReserveStorageResponse(false, limit.MissingFor(extra), false));
        }
        else if (extra < 0)
            limit.Release(-extra);

        if (active)
            reservation!.Resize(target);
        else if (reservation is not null)
            reservation.Reopen(target, clock.UtcNow);
        else
            reservations.Add(
                StorageReservation.Open(
                    command.TenantId,
                    command.ReservationId,
                    command.RequestingService,
                    target,
                    clock.UtcNow
                )
            );
        await unitOfWork.SaveChangesAsync(ct);
        return Result.Success(new ReserveStorageResponse(true, 0, false));
    }
}

public static class StorageReservationConfirmedConsumer
{
    public static async Task Handle(
        StorageReservationConfirmedIntegrationEvent evt,
        IStorageReservationRepository reservations,
        IUnitOfWork unitOfWork,
        CancellationToken ct
    )
    {
        // Si ya se cerró no se reabre: el resultado sigue protegido por la espera.
        if (await reservations.GetAsync(evt.TenantId, evt.ReservationId, ct) is not { IsActive: true } reservation)
            return;
        reservation.Confirm();
        await unitOfWork.SaveChangesAsync(ct);
    }
}

public static class StorageReservationReleasedConsumer
{
    public static Task Handle(
        StorageReservationReleasedIntegrationEvent evt,
        StorageReservationCloser closer,
        CancellationToken ct
    ) => closer.CloseAsync(evt.TenantId, evt.ReservationId, onlyIfExpired: false, ct);
}

/// <summary>Libera una reserva que nadie confirmó o que llegó a su tope. La despacha HeldFileReleaseService.</summary>
public sealed record ExpireStorageReservationCommand(Guid TenantId, Guid ReservationId);

public static class ExpireStorageReservationHandler
{
    // Pudo confirmarse entre la lista y este comando.
    public static Task Handle(
        ExpireStorageReservationCommand command,
        StorageReservationCloser closer,
        CancellationToken ct
    ) => closer.CloseAsync(command.TenantId, command.ReservationId, onlyIfExpired: true, ct);
}

/// <summary>Cierra una reserva y devuelve a la oficina lo que no se usó. Cerrarla dos veces no devuelve dos veces.</summary>
public sealed class StorageReservationCloser(
    IStorageLimitRepository limits,
    IStorageReservationRepository reservations,
    ISystemClock clock,
    IUnitOfWork unitOfWork
)
{
    public async Task CloseAsync(Guid tenantId, Guid reservationId, bool onlyIfExpired, CancellationToken ct)
    {
        var now = clock.UtcNow;
        var reservation = await reservations.GetAsync(tenantId, reservationId, ct);
        if (reservation is not { IsActive: true } || (onlyIfExpired && reservation.ExpiresAtUtc > now))
            return;

        var remaining = reservation.Close(now);
        (await limits.GetAsync(tenantId, ct))?.Release(remaining);
        await unitOfWork.SaveChangesAsync(ct);
    }
}

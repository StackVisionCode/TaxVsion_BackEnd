using BuildingBlocks.Results;
using Microsoft.Extensions.Logging;
using TaxVision.Mobile.Application.Trips.Abstractions;
using TaxVision.Mobile.Domain.Access;

namespace TaxVision.Mobile.Application.Access;

/// <summary>
/// Puerta de la app del cliente en Mobile: derecho de la oficina y gracia. En gracia se lee y se sincroniza lo empezado
/// antes de la pérdida; lo nuevo y los vehículos se rechazan con <c>state = Grace</c>. El modo de la política decide si
/// se deniega (<c>Enforce</c>), solo se registra (<c>Measure</c>) o no se mira (<c>Off</c>).
/// </summary>
public sealed class MobileAppAccessGate(
    IMobileAppAccessRepository accesses,
    IMobileAppAccessModeReader modes,
    ITripRepository trips,
    TimeProvider clock,
    ILogger<MobileAppAccessGate> logger
)
{
    public Task<Result> CanReadAsync(Guid tenantId, CancellationToken ct) =>
        CheckAsync(tenantId, "read", state => Task.FromResult(state.AllowsReading), ct);

    public Task<Result> CanManageVehiclesAsync(Guid tenantId, CancellationToken ct) =>
        CheckAsync(tenantId, "manage-vehicles", state => Task.FromResult(state.AllowsWriting), ct);

    public Task<Result> CanStartTripAsync(Guid tenantId, DateTimeOffset startedAt, CancellationToken ct) =>
        CheckAsync(
            tenantId,
            "start-trip",
            state => Task.FromResult(state.AllowsTripStartedAt(startedAt.UtcDateTime)),
            ct
        );

    /// <summary>Operar un viaje existente: en gracia, solo si empezó antes de la pérdida. Un id ajeno lo resuelve el handler.</summary>
    public Task<Result> CanSyncTripAsync(Guid tenantId, Guid customerId, Guid tripId, CancellationToken ct) =>
        CheckAsync(tenantId, "sync-trip", state => TripAllowedAsync(state, tenantId, customerId, tripId, ct), ct);

    private async Task<bool> TripAllowedAsync(
        MobileAppAccessState state,
        Guid tenantId,
        Guid customerId,
        Guid tripId,
        CancellationToken ct
    )
    {
        if (state.Status != MobileAppAccessStatus.Grace)
            return state.AllowsWriting;
        var trip = await trips.FindAsync(tenantId, customerId, tripId, ct);
        return trip is null || state.AllowsTripStartedAt(trip.StartedAtUtc);
    }

    private async Task<Result> CheckAsync(
        Guid tenantId,
        string operation,
        Func<MobileAppAccessState, Task<bool>> allows,
        CancellationToken ct
    )
    {
        var mode = await modes.GetAsync(ct);
        if (mode == MobileAppAccessMode.Off)
            return Result.Success();
        var access = await accesses.GetAsync(tenantId, ct);
        var state = access?.Resolve(clock.GetUtcNow().UtcDateTime) ?? MobileAppAccessState.Allowed;
        if (await allows(state))
            return Result.Success();

        logger.LogInformation(
            "Mobile app access {Outcome} for tenant {TenantId}: {Operation} in state {State} ({Mode}).",
            mode == MobileAppAccessMode.Measure ? "would deny" : "denied",
            tenantId,
            operation,
            state.Status,
            mode
        );
        return mode == MobileAppAccessMode.Measure
            ? Result.Success()
            : Result.Failure(MobileAppAccessErrors.NotIncluded(state));
    }
}

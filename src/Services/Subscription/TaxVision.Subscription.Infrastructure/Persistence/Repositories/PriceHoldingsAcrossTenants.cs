using Microsoft.EntityFrameworkCore;
using TaxVision.Subscription.Application.Abstractions;
using TaxVision.Subscription.Domain.AddOns;
using TaxVision.Subscription.Domain.Seats;

namespace TaxVision.Subscription.Infrastructure.Persistence.Repositories;

/// <summary>Lecturas entre oficinas para el admin de plataforma (vista previa de impacto y de migración de precio).
/// Sin seguimiento: solo leen.</summary>
public sealed class PriceHoldingsAcrossTenants(SubscriptionDbContext db) : IPriceHoldingsAcrossTenants
{
    public async Task<IReadOnlyList<TenantAddOn>> ListLiveAddOnsAsync(
        Guid addOnDefinitionId,
        CancellationToken ct = default
    ) =>
        await db
            .TenantAddOns.IgnoreQueryFilters()
            .AsNoTracking()
            .Where(addOn =>
                addOn.AddOnDefinitionId == addOnDefinitionId
                && (addOn.Status == AddOnStatus.Active || addOn.Status == AddOnStatus.PastDue)
            )
            .OrderBy(addOn => addOn.TenantId)
            .ToListAsync(ct);

    public async Task<IReadOnlyList<SubscriptionSeat>> ListLiveSeatsAsync(
        SeatType seatType,
        CancellationToken ct = default
    ) =>
        await db
            .Seats.IgnoreQueryFilters()
            .AsNoTracking()
            .Where(seat =>
                seat.Type == seatType && (seat.Status == SeatStatus.Active || seat.Status == SeatStatus.PastDue)
            )
            .OrderBy(seat => seat.TenantId)
            .ToListAsync(ct);
}

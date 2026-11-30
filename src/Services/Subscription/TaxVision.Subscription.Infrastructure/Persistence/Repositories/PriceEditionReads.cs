using Microsoft.EntityFrameworkCore;
using TaxVision.Subscription.Application.Abstractions;
using TaxVision.Subscription.Domain.AddOns;
using TaxVision.Subscription.Domain.Seats;

namespace TaxVision.Subscription.Infrastructure.Persistence.Repositories;

public sealed class PriceEditionReads(SubscriptionDbContext db) : IPriceEditionReads
{
    public Task<AddOnPriceEdition?> GetAddOnEditionAsync(Guid editionId, CancellationToken ct = default) =>
        db.Set<AddOnPriceEdition>()
            .AsNoTracking()
            .Include(edition => edition.Tiers)
            .FirstOrDefaultAsync(edition => edition.Id == editionId, ct);

    public Task<SeatPriceEdition?> GetSeatEditionAsync(Guid editionId, CancellationToken ct = default) =>
        db.Set<SeatPriceEdition>().AsNoTracking().FirstOrDefaultAsync(edition => edition.Id == editionId, ct);
}

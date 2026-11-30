using BuildingBlocks.Results;
using TaxVision.Subscription.Domain.AddOns;

namespace TaxVision.Subscription.Application.Catalog.Revisions;

/// <summary>
/// Decisión del dueño (2026-11-30): Starter ya no trae el portal web del cliente, así que se vende como add-on de
/// feature ($15/mes, $150/año). Crea y publica solo ese add-on, con la misma regla que
/// <see cref="CommercialAddOnsRevision"/>: un borrador se publica; uno publicado o retirado no se toca. Idempotente.
/// </summary>
public sealed class ClientPortalAddOnRevision : ICatalogRevision
{
    public string Id => "2026-11-30-client-portal-addon-published";

    public string Description => "Create and publish the client web portal add-on.";

    public async Task<Result<string>> ApplyAsync(CatalogRevisionContext context, CancellationToken ct)
    {
        if (context.AddOns is null)
            return Result.Failure<string>(
                new Error("CatalogRevision.AddOnsUnavailable", "The add-on catalog is not available to the revision.")
            );

        var items = CommercialAddOnCatalog.ClientPortalRelease;
        var counts = await CommercialAddOnsRevision.CreateAndPublishAsync(items, context.AddOns, context, ct);
        if (counts.IsFailure)
            return Result.Failure<string>(counts.Error);

        var (created, published) = counts.Value;
        return Result.Success($"created {created}; published {published}; skipped {items.Count - created}");
    }
}

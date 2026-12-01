using BuildingBlocks.Results;
using TaxVision.Subscription.Application.Catalog.Audit;
using TaxVision.Subscription.Domain.AddOns;

namespace TaxVision.Subscription.Application.Catalog.Revisions;

/// <summary>
/// Inv. 08 F2 (A-5): los requisitos de un add-on pasan de código a su definición. Siembra en cada add-on existente, en
/// cualquier estado, los mismos requisitos que tenía por código según lo que concede; uno que ya tiene requisitos no se
/// toca. No cambia qué se ofrece ni qué se vende. Idempotente.
/// </summary>
public sealed class AddOnPrerequisitesAsDataRevision : ICatalogRevision
{
    public string Id => "2026-12-01-addon-prerequisites-as-data";

    public string Description => "Store each add-on's prerequisites in its definition, with the same rules as before.";

    public async Task<Result<string>> ApplyAsync(CatalogRevisionContext context, CancellationToken ct)
    {
        if (context.AddOns is null)
            return Result.Failure<string>(
                new Error("CatalogRevision.AddOnsUnavailable", "The add-on catalog is not available to the revision.")
            );

        var seeded = 0;
        foreach (var listed in await context.AddOns.GetAllAsync(ct))
        {
            var seed = AddOnPrerequisites.SeedFor(listed.Entitlements.Select(entitlement => entitlement.Key.Value));
            if (seed.IsEmpty || !listed.Prerequisites.IsEmpty)
                continue;
            var definition = await context.AddOns.GetByIdForUpdateAsync(listed.Id, ct);
            if (definition is null)
                continue;

            var before = CatalogAuditViews.Of(definition);
            if (!definition.SeedPrerequisites(seed, CatalogRevisionContext.DeployActor, context.NowUtc))
                continue;
            seeded++;
            await CatalogAudit.RecordAsync(
                context.CatalogAudit,
                context.Actor,
                "addon.prerequisites_seeded",
                CatalogAuditViews.Target(definition),
                before,
                CatalogAuditViews.Of(definition),
                reason: context.CorrelationId,
                context.CorrelationId,
                context.NowUtc,
                ct
            );
        }

        return Result.Success($"seeded {seeded}");
    }
}

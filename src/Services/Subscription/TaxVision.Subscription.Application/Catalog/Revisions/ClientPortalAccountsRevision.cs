using System.Globalization;
using BuildingBlocks.Results;
using TaxVision.Subscription.Application.Catalog.Audit;
using TaxVision.Subscription.Application.Common;
using TaxVision.Subscription.Domain.AddOns;
using TaxVision.Subscription.Domain.Entitlements;
using TaxVision.Subscription.Domain.Plans;
using TaxVision.Subscription.Domain.Subscriptions;

namespace TaxVision.Subscription.Application.Catalog.Revisions;

/// <summary>
/// Inv. 08 F4 (D2, D9; 2026-12-01): clientes con acceso al portal o la app. Enterprise toma el valor de plataforma
/// (1,000). Pro (500) y Starter (150) publican una edición igual a la vigente con su cupo y pasan a ella a las oficinas
/// de la edición reemplazada. Crea y publica el paquete <c>addon.clients.portal_access</c> (+100, $15/$150). Corre
/// también en producción. Idempotente.
/// </summary>
public sealed class ClientPortalAccountsRevision : ICatalogRevision
{
    public string Id => "2026-12-01-client-portal-accounts";

    public string Description =>
        "Give Pro and Starter their clients-with-access limit, move their offices and publish the +100 pack.";

    public async Task<Result<string>> ApplyAsync(CatalogRevisionContext context, CancellationToken ct)
    {
        if (context.AddOns is null)
            return Result.Failure<string>(
                new Error("CatalogRevision.AddOnsUnavailable", "The add-on catalog is not available to the revision.")
            );

        var changes = new List<string>();
        foreach (
            var (code, limit) in new[]
            {
                ("pro", ClientAccessEntitlementCatalog.ProPortalAccounts),
                ("starter", ClientAccessEntitlementCatalog.StarterPortalAccounts),
            }
        )
        {
            var edition = await ApplyEditionAsync(code, limit, context, ct);
            if (edition.IsFailure)
                return edition;
            changes.Add(edition.Value);
        }

        var items = CommercialAddOnCatalog.ClientAccountsRelease;
        var counts = await CommercialAddOnsRevision.CreateAndPublishAsync(items, context.AddOns, context, ct);
        if (counts.IsFailure)
            return Result.Failure<string>(counts.Error);
        changes.Add($"pack: created {counts.Value.Created}; published {counts.Value.Published}");
        return Result.Success(string.Join("; ", changes));
    }

    private static async Task<Result<string>> ApplyEditionAsync(
        string code,
        int limit,
        CatalogRevisionContext context,
        CancellationToken ct
    )
    {
        EntitlementSeed[] targets =
        [
            new(
                ClientAccessEntitlementCatalog.MaxPortalAccounts,
                EntitlementValueType.Int,
                limit.ToString(CultureInfo.InvariantCulture)
            ),
        ];
        var listed = (await context.Plans.GetAllAsync(ct)).FirstOrDefault(plan => plan.Code.Value == code);
        var plan = listed is null ? null : await context.Plans.GetByIdForUpdateAsync(listed.Id, ct);
        if (plan?.GetPublishedVersion() is not { } previous)
            return Result.Success($"{code}: no published edition");
        if (plan.PublishedEditionDefines(targets))
            return Result.Success($"{code}: already current");
        if (plan.HasDraftEdition)
            return Result.Success($"{code}: another draft pending; left alone");

        var before = CatalogAuditViews.Of(plan);
        var draft = plan.PrepareDraftEdition(targets, CatalogRevisionContext.DeployActor, context.NowUtc);
        if (draft.IsFailure)
            return Result.Failure<string>(draft.Error);
        var published = plan.PublishVersion(
            draft.Value.Id,
            context.NowUtc,
            CatalogRevisionContext.DeployActor,
            context.NowUtc
        );
        if (published.IsFailure)
            return Result.Failure<string>(published.Error);

        await CatalogAudit.RecordIfChangedAsync(
            context.CatalogAudit,
            context.Actor,
            "catalog.revision",
            CatalogAuditViews.Target(plan),
            before,
            CatalogAuditViews.Of(plan),
            reason: context.CorrelationId,
            context.CorrelationId,
            context.NowUtc,
            ct
        );

        var moved = await MoveOfficesAsync(plan, previous.Id, draft.Value.Id, context, ct);
        return Result.Success($"{code}: edition v{draft.Value.VersionNumber}, moved {moved}");
    }

    // Solo las oficinas de la edición reemplazada: la nueva es igual salvo por el cupo de clientes con acceso.
    private static async Task<int> MoveOfficesAsync(
        SubscriptionPlan plan,
        Guid from,
        Guid to,
        CatalogRevisionContext context,
        CancellationToken ct
    )
    {
        var moved = 0;
        foreach (var subscription in await context.Subscriptions.ListByPlanAcrossTenantsAsync(plan.Id, ct))
        {
            if (subscription.PlanVersionId != from)
                continue;
            if (
                subscription
                    .RebaselineVersion(
                        plan,
                        to,
                        "Clients with access",
                        CatalogRevisionContext.DeployActor,
                        context.NowUtc
                    )
                    .IsFailure
            )
                continue;

            moved++;
            await AuditEntryFactory.AppendAsync(
                context.TenantAudit,
                subscription.TenantId,
                nameof(TenantSubscription),
                subscription.Id,
                "subscription.version_rebaselined",
                CatalogRevisionContext.DeployActor,
                context.CorrelationId,
                new { PlanCode = plan.Code.Value, PlanVersionId = from },
                new { PlanCode = plan.Code.Value, PlanVersionId = to },
                context.CorrelationId,
                context.NowUtc,
                ct
            );
        }
        return moved;
    }
}

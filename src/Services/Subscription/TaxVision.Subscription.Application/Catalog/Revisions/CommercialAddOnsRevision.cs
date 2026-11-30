using BuildingBlocks.Results;
using TaxVision.Subscription.Application.Abstractions;
using TaxVision.Subscription.Application.Catalog.Audit;
using TaxVision.Subscription.Domain.AddOns;
using TaxVision.Subscription.Domain.ValueObjects;

namespace TaxVision.Subscription.Application.Catalog.Revisions;

/// <summary>
/// Inv. 04 F8 (COM-014, COM-014b, APP-005; decisión del dueño COM-F8-PUB 2026-11-30): crea y publica los add-ons
/// nuevos con precio aprobado (<see cref="CommercialAddOnCatalog"/>); se venden según su elegibilidad y su grupo
/// excluyente. Un borrador de una corrida anterior se publica; un código ya publicado o retirado no se toca (ni precio ni
/// nombre). Publicar y retirar después siguen en los endpoints de admin. Además, el add-on de Mileage concede también la
/// app del cliente; hoy no cambia nada porque toda edición vigente ya trae <c>access.client_mobile</c> en True.
/// Idempotente.
/// </summary>
public sealed class CommercialAddOnsRevision : ICatalogRevision
{
    public string Id => "2026-11-30-commercial-addons-published";

    public string Description =>
        "Create and publish the approved commercial add-ons and let Mileage grant the client mobile app.";

    public async Task<Result<string>> ApplyAsync(CatalogRevisionContext context, CancellationToken ct)
    {
        if (context.AddOns is null)
            return Result.Failure<string>(
                new Error("CatalogRevision.AddOnsUnavailable", "The add-on catalog is not available to the revision.")
            );

        var counts = await CreateAndPublishAsync(CommercialAddOnCatalog.FirstRelease, context.AddOns, context, ct);
        if (counts.IsFailure)
            return Result.Failure<string>(counts.Error);
        var mileage = await GrantMileageExtrasAsync(context.AddOns, context, ct);
        if (mileage.IsFailure)
            return mileage;

        var (created, published) = counts.Value;
        return Result.Success(
            $"created {created}; published {published}; "
                + $"skipped {CommercialAddOnCatalog.FirstRelease.Count - created}; {mileage.Value}"
        );
    }

    /// <summary>
    /// Crea en borrador los que faltan y publica los borradores; uno publicado o retirado no se toca. Lo reutiliza
    /// <see cref="ClientPortalAddOnRevision"/>.
    /// </summary>
    internal static async Task<Result<(int Created, int Published)>> CreateAndPublishAsync(
        IReadOnlyList<CommercialAddOnDefinition> items,
        IAddOnDefinitionRepository addOns,
        CatalogRevisionContext context,
        CancellationToken ct
    )
    {
        var (created, published) = (0, 0);
        foreach (var item in items)
        {
            var listed = await addOns.GetByCodeAsync(item.Code, ct);
            var definition = listed switch
            {
                null => await CreateAsync(item, addOns, context, ct),
                { Status: AddOnDefinitionStatus.Draft } => Result.Success(
                    await addOns.GetByIdForUpdateAsync(listed.Id, ct)
                ),
                _ => Result.Success<AddOnDefinition?>(null),
            };
            if (definition.IsFailure)
                return Result.Failure<(int, int)>(definition.Error);
            created += listed is null ? 1 : 0;

            var publish = await PublishDraftAsync(definition.Value, context, ct);
            if (publish.IsFailure)
                return Result.Failure<(int, int)>(publish.Error);
            published += publish.Value ? 1 : 0;
        }

        return Result.Success((created, published));
    }

    private static async Task<Result<AddOnDefinition?>> CreateAsync(
        CommercialAddOnDefinition item,
        IAddOnDefinitionRepository addOns,
        CatalogRevisionContext context,
        CancellationToken ct
    )
    {
        var draft = item.BuildDraft(context.NowUtc);
        if (draft.IsFailure)
            return Result.Failure<AddOnDefinition?>(draft.Error);
        await addOns.AddAsync(draft.Value, ct);
        await AuditAsync(context, "addon.created", draft.Value, before: null, ct);
        return Result.Success<AddOnDefinition?>(draft.Value);
    }

    // Solo un borrador se publica; uno publicado o retirado queda como está.
    private static async Task<Result<bool>> PublishDraftAsync(
        AddOnDefinition? definition,
        CatalogRevisionContext context,
        CancellationToken ct
    )
    {
        if (definition is not { Status: AddOnDefinitionStatus.Draft })
            return Result.Success(false);

        var before = CatalogAuditViews.Of(definition);
        var published = definition.Publish(CatalogRevisionContext.DeployActor, context.NowUtc);
        if (published.IsFailure)
            return Result.Failure<bool>(published.Error);
        await AuditAsync(context, "addon.published", definition, before, ct);
        return Result.Success(true);
    }

    private static async Task<Result<string>> GrantMileageExtrasAsync(
        IAddOnDefinitionRepository addOns,
        CatalogRevisionContext context,
        CancellationToken ct
    )
    {
        const string moduleCode = "mileage";
        var listed = await addOns.GetByCodeAsync($"module-addon-{moduleCode}", ct);
        var shadow = listed is null ? null : await addOns.GetByIdForUpdateAsync(listed.Id, ct);
        if (shadow is null)
            return Result.Success("mileage add-on not found");

        var before = CatalogAuditViews.Of(shadow);
        var granted = 0;
        foreach (var feature in ModuleAddOnGrants.ExtraFeaturesFor(moduleCode))
        {
            var added = shadow.GrantFeatureAlso(EntitlementKey.Create(feature).Value, Guid.Empty, context.NowUtc);
            if (added.IsFailure)
                return Result.Failure<string>(added.Error);
            granted += added.Value ? 1 : 0;
        }

        if (granted > 0)
            await AuditAsync(context, "addon.grant_added", shadow, before, ct);
        return Result.Success(granted > 0 ? "mileage grants the client app" : "mileage already grants the client app");
    }

    private static Task AuditAsync(
        CatalogRevisionContext context,
        string action,
        AddOnDefinition definition,
        object? before,
        CancellationToken ct
    ) =>
        CatalogAudit.RecordAsync(
            context.CatalogAudit,
            context.Actor,
            action,
            CatalogAuditViews.Target(definition),
            before,
            CatalogAuditViews.Of(definition),
            reason: context.CorrelationId,
            context.CorrelationId,
            context.NowUtc,
            ct
        );
}

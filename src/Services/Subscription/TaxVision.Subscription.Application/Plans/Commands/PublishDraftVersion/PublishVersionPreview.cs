using System.Globalization;
using BuildingBlocks.Entitlements;
using BuildingBlocks.Results;
using TaxVision.Subscription.Application.Abstractions;
using TaxVision.Subscription.Application.Catalog.Confirmation;
using TaxVision.Subscription.Application.Common;
using TaxVision.Subscription.Application.Usage;
using TaxVision.Subscription.Domain.Plans;
using TaxVision.Subscription.Domain.Subscriptions;

namespace TaxVision.Subscription.Application.Plans.Commands.PublishDraftVersion;

/// <summary>V2-F6-L06: qué pasaría al publicar esta edición. No cambia nada.</summary>
public sealed record PreviewPublishVersionQuery(Guid PlanId, Guid VersionId);

/// <summary>Una clave cuyo valor cambia frente a la edición publicada hoy.</summary>
public sealed record PublishKeyChange(string Key, string? From, string? To);

/// <summary>Una oficina del plan que ya usa más que el nuevo cupo de una clave.</summary>
public sealed record PublishOfficeOverLimit(Guid TenantId, string Key, long Used, long Limit);

public sealed record PublishVersionPreview(
    Guid PlanId,
    string PlanCode,
    Guid VersionId,
    int VersionNumber,
    int AffectedOffices,
    IReadOnlyList<PublishKeyChange> KeysChanging,
    IReadOnlyList<PublishOfficeOverLimit> OfficesOverNewLimit,
    string PreviewToken,
    DateTime PreviewExpiresAtUtc
);

public static class PublishPreviewErrors
{
    public static readonly Error Required = new(
        "Plan.PublishPreviewRequired",
        "Preview the publication first and send its preview token."
    );

    public static readonly Error Expired = new(
        "Plan.PublishPreviewExpired",
        "The preview expired. Preview the publication again and confirm."
    );

    public static readonly Error Stale = new(
        "Plan.PublishPreviewStale",
        "Something changed since the preview. Preview it again and confirm."
    );
}

/// <summary>
/// Arma la vista previa de publicar una edición: oficinas del plan, claves que cambian frente a la publicada y
/// oficinas cuyo consumo medido ya supera el nuevo cupo. La usa también la publicación para validar el token. El
/// reconciliador del catálogo no pasa por aquí: publica desde el agregado.
/// </summary>
public sealed class PublishVersionPreviewer(
    IPlanRepository plans,
    IModuleRepository modules,
    IPlanSubscriptionsAcrossTenants subscriptions,
    ITenantUsageSummaryRepository usage
)
{
    /// <summary><paramref name="expiresAtUtc"/> null = token nuevo; con valor, recalcula el de ese token.</summary>
    public async Task<Result<PublishVersionPreview>> PreviewAsync(
        Guid planId,
        Guid versionId,
        DateTime nowUtc,
        CancellationToken ct,
        DateTime? expiresAtUtc = null
    )
    {
        var plan = await plans.GetByIdAsync(planId, ct);
        if (plan is null)
            return Result.Failure<PublishVersionPreview>(new Error("Plan.NotFound", "Plan not found."));

        var draft = plan.Versions.FirstOrDefault(version => version.Id == versionId);
        if (draft is null || draft.Status != PlanVersionStatus.Draft)
            return Result.Failure<PublishVersionPreview>(
                new Error("Plan.VersionNotDraft", "Only a draft edition can be published.")
            );

        // Sin catálogo de módulos no se puede medir: la vista previa sale sin claves, no bloquea.
        var catalog = await modules.GetAllAsync(ct);
        var target = Values(draft, catalog);
        var published = plan.GetPublishedVersion();
        var current = published is null ? Empty : Values(published, catalog);

        var changes = current
            .Keys.Union(target.Keys, StringComparer.Ordinal)
            .Order(StringComparer.Ordinal)
            .Select(key => new PublishKeyChange(key, current.GetValueOrDefault(key), target.GetValueOrDefault(key)))
            .Where(change => !string.Equals(change.From, change.To, StringComparison.OrdinalIgnoreCase))
            .ToList();

        var offices = (await subscriptions.ListByPlanAcrossTenantsAsync(planId, ct))
            .Where(office => office.Status is not (SubscriptionStatus.Cancelled or SubscriptionStatus.Expired))
            .OrderBy(office => office.TenantId)
            .ToList();
        var over = new List<PublishOfficeOverLimit>();
        foreach (var office in offices)
        foreach (var row in await usage.GetLatestPerKeyAsync(office.TenantId, ct))
            if (Limit(target.GetValueOrDefault(row.Key)) is { } limit && row.Used > limit)
                over.Add(new PublishOfficeOverLimit(office.TenantId, row.Key, row.Used, limit));
        over = [.. over.OrderBy(o => o.TenantId).ThenBy(o => o.Key, StringComparer.Ordinal)];

        var expires = expiresAtUtc ?? nowUtc + ExpiringPreviewToken.Lifetime;
        var state = string.Join(
            '|',
            "publish-version",
            plan.Id,
            Convert.ToHexString(plan.RowVersion),
            draft.Id,
            string.Join(',', changes.Select(c => $"{c.Key}={c.To}")),
            string.Join(',', offices.Select(o => o.TenantId)),
            string.Join(',', over.Select(o => $"{o.TenantId}:{o.Key}"))
        );

        return Result.Success(
            new PublishVersionPreview(
                plan.Id,
                plan.Code.Value,
                draft.Id,
                draft.VersionNumber,
                offices.Count,
                changes,
                over,
                ExpiringPreviewToken.Issue(expires, state),
                expires
            )
        );
    }

    /// <summary>Token presente, vigente y del mismo estado; si no, el error que corresponde.</summary>
    public async Task<Result> EnsureTokenAsync(Guid planId, Guid versionId, string? token, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(token))
            return Result.Failure(PublishPreviewErrors.Required);
        if (!ExpiringPreviewToken.TryReadExpiry(token, out var expiresAtUtc))
            return Result.Failure(PublishPreviewErrors.Stale);

        var nowUtc = DateTime.UtcNow;
        if (ExpiringPreviewToken.IsExpired(expiresAtUtc, nowUtc))
            return Result.Failure(PublishPreviewErrors.Expired);

        var preview = await PreviewAsync(planId, versionId, nowUtc, ct, expiresAtUtc);
        if (preview.IsFailure)
            return Result.Failure(preview.Error);
        return CatalogConfirmation.Matches(preview.Value.PreviewToken, token)
            ? Result.Success()
            : Result.Failure(PublishPreviewErrors.Stale);
    }

    private static readonly IReadOnlyDictionary<string, string> Empty = new Dictionary<string, string>();

    private static IReadOnlyDictionary<string, string> Values(
        SubscriptionPlanVersion version,
        IReadOnlyCollection<Domain.Catalog.Module> catalog
    ) => catalog.Count > 0 && EditionValues.Of(version, catalog) is { IsSuccess: true } values ? values.Value : Empty;

    private static long? Limit(string? value) =>
        value is null || EntitlementValue.IsUnlimitedLiteral(value) ? null
        : long.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var number) ? number
        : null;
}

/// <summary>La vista previa no guarda nada.</summary>
public static class PreviewPublishVersionHandler
{
    public static Task<Result<PublishVersionPreview>> Handle(
        PreviewPublishVersionQuery query,
        PublishVersionPreviewer previewer,
        CancellationToken ct
    ) => previewer.PreviewAsync(query.PlanId, query.VersionId, DateTime.UtcNow, ct);
}

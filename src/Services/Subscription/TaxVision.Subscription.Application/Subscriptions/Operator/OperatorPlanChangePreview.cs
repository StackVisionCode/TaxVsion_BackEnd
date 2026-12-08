using System.Globalization;
using BuildingBlocks.Entitlements;
using BuildingBlocks.Results;
using TaxVision.Subscription.Application.Abstractions;
using TaxVision.Subscription.Application.Catalog.Confirmation;
using TaxVision.Subscription.Application.Common;
using TaxVision.Subscription.Application.Quotas;
using TaxVision.Subscription.Application.Subscriptions.Queries;
using TaxVision.Subscription.Application.Usage;
using TaxVision.Subscription.Domain.Quotas;

namespace TaxVision.Subscription.Application.Subscriptions.Operator;

/// <summary>V2-F6-L04: simulación del cambio de plan de una oficina pedida por el operador. No cambia nada.</summary>
public sealed record PreviewPlanChangeByOperatorQuery(Guid TenantId, string PlanCode, string? BillingCycle);

/// <summary>Una clave que cambia con el plan destino y el consumo medido de la oficina, si lo hay.</summary>
public sealed record EntitlementDeltaResponse(string Key, string? From, string? To, long? Used);

/// <summary>
/// Lo mismo que ve la oficina (<see cref="Change"/>) más el delta de claves, las que quedarían por debajo del consumo,
/// las que bloquearían por estar en Enforce y el token de la vista previa, que caduca.
/// </summary>
public sealed record OperatorPlanChangePreviewResponse(
    PlanChangePreviewResponse Change,
    IReadOnlyList<EntitlementDeltaResponse> EntitlementDelta,
    IReadOnlyList<string> KeysBelowUsage,
    IReadOnlyList<string> EnforcedQuotaBlocks,
    string PreviewToken,
    DateTime PreviewExpiresAtUtc
);

/// <summary>Token de la simulación del cambio de plan: el de vista previa con caducidad.</summary>
public static class PlanChangePreviewToken
{
    public static TimeSpan Lifetime => ExpiringPreviewToken.Lifetime;

    public static string Issue(DateTime expiresAtUtc, string state) => ExpiringPreviewToken.Issue(expiresAtUtc, state);

    public static bool TryReadExpiry(string? token, out DateTime expiresAtUtc) =>
        ExpiringPreviewToken.TryReadExpiry(token, out expiresAtUtc);

    public static bool IsExpired(DateTime expiresAtUtc, DateTime nowUtc) =>
        ExpiringPreviewToken.IsExpired(expiresAtUtc, nowUtc);
}

/// <summary>
/// Arma la simulación con las mismas piezas que la vista previa de la oficina (resolución, cotización y encaje) y
/// la amplía con lo que el operador necesita para decidir. La usa también el cambio confirmado para validar el token.
/// </summary>
public sealed class OperatorPlanChangePreviewer(
    ISubscriptionRepository subscriptions,
    IPlanRepository plans,
    IModuleRepository modules,
    ISubscriptionSeatRepository seats,
    ITenantAddOnRepository addOns,
    IAddOnDefinitionRepository addOnDefinitions,
    ISeatPricingRepository seatPricing,
    PlanChangeFitCheck fitCheck,
    ITenantUsageSummaryRepository usage,
    IQuotaEnforcementModeRepository quotaModes
)
{
    public const string SeatsKey = "seats.max";

    /// <summary><paramref name="expiresAtUtc"/> null = token nuevo; con valor, recalcula el de ese token.</summary>
    public async Task<Result<OperatorPlanChangePreviewResponse>> PreviewAsync(
        Guid tenantId,
        string planCode,
        string? billingCycle,
        DateTime nowUtc,
        CancellationToken ct,
        DateTime? expiresAtUtc = null
    )
    {
        var change = await GetPlanChangePreviewHandler.Handle(
            new GetPlanChangePreviewQuery(tenantId, planCode, billingCycle),
            subscriptions,
            plans,
            seats,
            addOns,
            addOnDefinitions,
            seatPricing,
            fitCheck,
            ct
        );
        if (change.IsFailure)
            return Result.Failure<OperatorPlanChangePreviewResponse>(change.Error);

        var subscription = (await subscriptions.GetByTenantIdAsync(tenantId, ct))!;
        var resolved = await PlanChangeResolver.ResolveAsync(subscription, planCode, billingCycle, plans, ct);
        if (resolved.IsFailure)
            return Result.Failure<OperatorPlanChangePreviewResponse>(resolved.Error);

        var used = (await usage.GetLatestPerKeyAsync(tenantId, ct))
            .GroupBy(row => row.Key, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.First().Used, StringComparer.Ordinal);
        var delta = await DeltaAsync(subscription, resolved.Value, used, ct);

        var below = delta
            .Where(entry => entry.Used is { } amount && Limit(entry.To) is { } limit && amount > limit)
            .Select(entry => entry.Key)
            .ToList();
        // Los asientos ocupados los mide Auth, no el resumen de consumo.
        if (
            change.Value.OccupiedSeats is { } occupied
            && occupied > change.Value.SeatsAfterChange
            && !below.Contains(SeatsKey)
        )
            below.Add(SeatsKey);
        // El almacenamiento usado lo mide CloudStorage y cuenta los paquetes comprados.
        below.AddRange(
            (change.Value.Consequences ?? [])
                .Where(item => item.Blocking)
                .Select(item => item.Key)
                .Except(below)
                .ToList()
        );
        below.Sort(StringComparer.Ordinal);

        var modes = await ListQuotaEnforcementModesHandler.ModesByKeyAsync(quotaModes, ct);
        var enforced = below
            .Where(key => modes.TryGetValue(key, out var mode) && mode == QuotaEnforcementState.Enforce)
            .ToList();

        var expires = expiresAtUtc ?? nowUtc + PlanChangePreviewToken.Lifetime;
        var state = string.Join(
            '|',
            tenantId,
            subscription.Version,
            subscription.PlanVersionId,
            subscription.BillingCycle,
            change.Value.Direction,
            change.Value.ToPlanCode,
            change.Value.BillingCycle,
            change.Value.AmountCents,
            change.Value.Currency,
            change.Value.BlockedReason,
            string.Join(',', below)
        );

        return Result.Success(
            new OperatorPlanChangePreviewResponse(
                change.Value,
                delta,
                below,
                enforced,
                PlanChangePreviewToken.Issue(expires, state),
                expires
            )
        );
    }

    // Toda clave cuyo valor de edición cambia, con el consumo medido de la oficina.
    private async Task<IReadOnlyList<EntitlementDeltaResponse>> DeltaAsync(
        Domain.Subscriptions.TenantSubscription subscription,
        PlanChangeResolution change,
        IReadOnlyDictionary<string, long> used,
        CancellationToken ct
    )
    {
        var current = PlanPricing.FindVersion(
            await plans.GetByIdAsync(subscription.PlanId, ct),
            subscription.PlanVersionId
        );
        var catalog = await modules.GetAllAsync(ct);
        if (current is null || catalog.Count == 0)
            return [];

        var from = EditionValues.Of(current, catalog);
        var to = EditionValues.Of(change.PlanVersion, catalog);
        if (from.IsFailure || to.IsFailure)
            return [];

        return from
            .Value.Keys.Union(to.Value.Keys, StringComparer.Ordinal)
            .Order(StringComparer.Ordinal)
            .Select(key => (Key: key, From: from.Value.GetValueOrDefault(key), To: to.Value.GetValueOrDefault(key)))
            .Where(entry => !string.Equals(entry.From, entry.To, StringComparison.OrdinalIgnoreCase))
            .Select(entry => new EntitlementDeltaResponse(
                entry.Key,
                entry.From,
                entry.To,
                used.TryGetValue(entry.Key, out var amount) ? amount : null
            ))
            .ToList();
    }

    private static long? Limit(string? value) =>
        value is null || EntitlementValue.IsUnlimitedLiteral(value) ? null
        : long.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var number) ? number
        : null;
}

/// <summary>La simulación no guarda nada.</summary>
public static class PreviewPlanChangeByOperatorHandler
{
    public static Task<Result<OperatorPlanChangePreviewResponse>> Handle(
        PreviewPlanChangeByOperatorQuery query,
        OperatorPlanChangePreviewer previewer,
        CancellationToken ct
    ) => previewer.PreviewAsync(query.TenantId, query.PlanCode, query.BillingCycle, DateTime.UtcNow, ct);
}

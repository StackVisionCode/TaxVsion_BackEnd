using System.Globalization;
using BuildingBlocks.Results;
using TaxVision.Subscription.Application.Abstractions;
using TaxVision.Subscription.Application.Common;
using TaxVision.Subscription.Domain.AddOns;
using TaxVision.Subscription.Domain.Entitlements;
using TaxVision.Subscription.Domain.Subscriptions;

namespace TaxVision.Subscription.Application.AddOns;

/// <summary>
/// Si este tenant puede comprar este add-on ahora. Lo comparten los DOS caminos de compra — off-session
/// (<c>POST /addons</c>) y checkout hosteado (<c>POST /addons/checkout</c>) — para que no se pueda esquivar un
/// guard eligiendo el otro camino.
/// </summary>
public sealed class AddOnPurchaseEligibility(
    ISubscriptionRepository subscriptions,
    IPlanRepository plans,
    IModuleRepository modules,
    IAddOnDefinitionRepository addOnDefinitions,
    ISubscriptionTenantSettingsRepository settingsRepository,
    ITenantAddOnRepository tenantAddOns,
    ITenantEntitlementOverrideRepository overrides,
    ICapabilityAvailabilityRepository capabilities
)
{
    public async Task<Result<(TenantSubscription Subscription, AddOnDefinition Definition)>> EnsurePurchasableAsync(
        Guid tenantId,
        string? addOnCode,
        int quantity,
        CancellationToken ct
    )
    {
        var validQuantity = AddOnPurchasePolicy.EnsureValidQuantity(quantity);
        if (validQuantity.IsFailure)
            return Fail(validQuantity.Error);

        var subscription = await subscriptions.GetByTenantIdAsync(tenantId, ct);
        if (subscription is null)
            return Fail("Subscription.NotFound", "Subscription does not exist.");

        var allowed = AddOnPurchasePolicy.EnsureSubscriptionAllows(subscription);
        if (allowed.IsFailure)
            return Fail(allowed.Error);

        var settings = await settingsRepository.GetByTenantIdAsync(tenantId, ct);
        if (settings is not null && !settings.AllowAddons)
            return Fail("AddOn.NotAllowed", "This tenant does not allow add-on purchases.");

        var definition = await addOnDefinitions.GetByCodeAsync(
            addOnCode?.Trim().ToLowerInvariant() ?? string.Empty,
            ct
        );
        if (definition is null || definition.Status != AddOnDefinitionStatus.Published)
            return Fail("AddOnDefinition.NotFound", "Add-on does not exist.");
        var allowedQuantity = definition.EnsureQuantityAllowed(quantity);
        if (allowedQuantity.IsFailure)
            return Fail(allowedQuantity.Error);

        if (string.Equals(definition.Category, "module", StringComparison.OrdinalIgnoreCase))
        {
            var moduleCodes = definition
                .Features.Where(feature =>
                    feature.Enabled && feature.FeatureKey.Value.StartsWith("module.", StringComparison.Ordinal)
                )
                .Select(feature => feature.FeatureKey.Value["module.".Length..])
                .Take(2)
                .ToArray();
            var module = moduleCodes.Length == 1 ? await modules.GetByCodeAsync(moduleCodes[0], ct) : null;
            if (module is null || !module.IsSellableAsAddon || definition.Code.Value != module.AddOnCode)
                return Fail("AddOnDefinition.NotFound", "Add-on does not exist.");
        }

        // D-3: lo que solo da algo en pausa no se vende por ningún camino.
        if (definition.IsFullyPausedBy(await capabilities.GetPausedKeysAsync(ct)))
            return Fail("AddOn.ComingSoon", "This add-on is coming soon.");

        // C6 — no cobrar por algo que el plan ya trae ni por el mismo add-on dos veces.
        var owned = await tenantAddOns.GetByTenantIdAsync(tenantId, ct);
        if (AddOnEligibilityRules.AlreadyOwned(definition, owned))
            return Fail("AddOn.AlreadyActive", "This add-on is already active for your office.");
        if (AddOnEligibilityRules.CancelledButActiveUntil(definition, owned, DateTime.UtcNow) is { } until)
            return Fail(
                new Error(
                    "AddOn.CancelledStillActive",
                    "You cancelled this add-on, but it stays active until "
                        + until.ToString("MMMM d, yyyy", CultureInfo.InvariantCulture)
                        + ". You can buy it again after that."
                ).WithParams(("untilUtc", until))
            );

        // CAT-F3.4 — guard mutex: dos add-ons del mismo MutexGroup no coexisten (p.ej. storage small
        // y storage large). Para cambiar de tamaño hay que cancelar el actual primero. Hacerlo acá
        // en lugar de en el aggregate TenantAddOn porque necesita leer el catálogo (MutexGroup vive
        // en AddOnDefinition, no en TenantAddOn), y ambos handlers (off-session y checkout) deben
        // ver el guard sin duplicar la consulta.
        if (definition.MutexGroup is not null)
        {
            foreach (var ownedAddOn in owned)
            {
                if (!ownedAddOn.BlocksAnotherPurchase)
                    continue;
                if (string.Equals(ownedAddOn.AddOnCode, definition.Code.Value, StringComparison.OrdinalIgnoreCase))
                    continue;

                var ownedDefinition = await addOnDefinitions.GetByCodeAsync(ownedAddOn.AddOnCode, ct);
                if (ownedDefinition?.MutexGroup is null)
                    continue;
                if (
                    !string.Equals(
                        ownedDefinition.MutexGroup,
                        definition.MutexGroup,
                        StringComparison.OrdinalIgnoreCase
                    )
                )
                    continue;

                return Fail(
                    "AddOn.MutexGroupConflict",
                    $"Cannot purchase this add-on while '{ownedAddOn.AddOnCode}' is active (same group '{definition.MutexGroup}'). Cancel it first."
                );
            }
        }

        var edition = await EditionAsync(subscription, tenantId, owned, ct);
        if (edition.IsFailure)
            return Fail(edition.Error);
        var (enabledModules, values) = edition.Value;
        if (AddOnEligibilityRules.IsIncludedInEdition(definition, enabledModules, values))
            return Fail("AddOn.AlreadyIncludedInPlan", "Your plan already includes this add-on.");
        if (AddOnEligibilityRules.MissingPrerequisite(definition, values) is { } missing)
            return Fail(
                new Error(
                    "AddOn.PrerequisiteMissing",
                    "Your plan does not include what this add-on extends."
                ).WithParams(("key", missing))
            );

        return Result.Success((subscription, definition));
    }

    /// <summary>
    /// Módulos y valores que el plan le da al cliente, con la misma regla que <c>EntitlementSnapshotBuilder</c> (la
    /// que concede el acceso): edición contratada + plataforma + módulos base, con sus excepciones y lo que conceden
    /// sus add-ons activos. Así nunca se vende algo que ya tiene.
    /// </summary>
    private async Task<
        Result<(IReadOnlyList<string> Modules, IReadOnlyDictionary<string, string> Values)>
    > EditionAsync(
        TenantSubscription subscription,
        Guid tenantId,
        IReadOnlyList<TenantAddOn> owned,
        CancellationToken ct
    )
    {
        var plan = await plans.GetByIdAsync(subscription.PlanId, ct);
        var version = PlanPricing.FindVersion(plan, subscription.PlanVersionId);
        if (version is null)
            return Result.Failure<(IReadOnlyList<string>, IReadOnlyDictionary<string, string>)>(
                new Error("Plan.ContractedVersionNotFound", "The contracted plan edition does not exist.")
            );

        var catalog = await modules.GetAllAsync(ct);
        var enabled = ContractedEntitlementPolicy.EnabledModules(version, catalog);
        var values = EditionValues.Of(version, catalog);
        if (enabled.IsFailure || values.IsFailure)
            return Result.Failure<(IReadOnlyList<string>, IReadOnlyDictionary<string, string>)>(
                enabled.IsFailure ? enabled.Error : values.Error
            );
        var effective = await TenantEligibilityValues.OfAsync(
            values.Value,
            tenantId,
            owned,
            overrides,
            addOnDefinitions,
            DateTime.UtcNow,
            ct
        );
        return Result.Success((enabled.Value, effective));
    }

    private static Result<(TenantSubscription, AddOnDefinition)> Fail(string code, string message) =>
        Fail(new Error(code, message));

    private static Result<(TenantSubscription, AddOnDefinition)> Fail(Error error) =>
        Result.Failure<(TenantSubscription, AddOnDefinition)>(error);
}

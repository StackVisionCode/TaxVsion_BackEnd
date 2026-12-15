using BuildingBlocks.Results;
using TaxVision.Subscription.Application.Abstractions;
using TaxVision.Subscription.Application.AddOns;
using TaxVision.Subscription.Application.AddOns.Queries;
using TaxVision.Subscription.Application.Catalog.Capabilities;
using TaxVision.Subscription.Application.Catalog.Labels;
using TaxVision.Subscription.Application.Common;
using TaxVision.Subscription.Domain.AddOns;
using TaxVision.Subscription.Domain.Catalog;
using TaxVision.Subscription.Domain.Entitlements;
using TaxVision.Subscription.Domain.Plans;
using TaxVision.Subscription.Domain.Seats;
using TaxVision.Subscription.Domain.Subscriptions;
using TaxVision.Subscription.Domain.ValueObjects;

namespace TaxVision.Subscription.Application.Subscriptions.Queries;

/// <summary>
/// Read model del Account: plan contratado, período, cambio pendiente, asientos y catálogo de add-ons con
/// su elegibilidad, en una sola llamada para no encadenar cuatro desde el navegador.
/// </summary>
public static class GetAccountSubscriptionHandler
{
    /// <summary>Solo aplica a un plan sin tarifa cargada, donde el monto va en cero.</summary>
    private const string DefaultCurrency = "USD";

    /// <summary>Un asiento en estos estados ya no cuenta, mismo criterio que el snapshot de entitlements.</summary>
    private static readonly SeatStatus[] DeadSeatStatuses = [SeatStatus.Cancelled, SeatStatus.Expired];

    public static async Task<Result<AccountSubscriptionResponse>> Handle(
        GetAccountSubscriptionQuery query,
        ISubscriptionRepository subscriptions,
        IPlanRepository plans,
        IModuleRepository modules,
        ISubscriptionSeatRepository seats,
        IAddOnDefinitionRepository addOnDefinitions,
        ITenantAddOnRepository tenantAddOns,
        ISeatPurchaseIntentRepository seatIntents,
        IAddOnPurchaseIntentRepository addOnIntents,
        ITenantEntitlementOverrideRepository overrides,
        ICapabilityAvailabilityRepository capabilities,
        CancellationToken ct
    )
    {
        var subscription = await subscriptions.GetByTenantIdAsync(query.TenantId, ct);
        if (subscription is null)
            return Result.Failure<AccountSubscriptionResponse>(
                new Error("Subscription.NotFound", "Subscription does not exist.")
            );

        var plan = await plans.GetByIdAsync(subscription.PlanId, ct);
        if (plan is null)
            return Result.Failure<AccountSubscriptionResponse>(new Error("Plan.NotFound", "Plan does not exist."));

        // D4/D5: la edición CONTRATADA, nunca la publicada. El cliente conserva precio, límites y módulos.
        var version = PlanPricing.FindVersion(plan, subscription.PlanVersionId);
        if (version is null)
            return Result.Failure<AccountSubscriptionResponse>(
                new Error("Plan.ContractedVersionNotFound", "The contracted plan edition does not exist.")
            );

        var price = PlanPricing.ResolveBaseSubscriptionPrice(version, subscription.BillingCycle);

        // Misma regla que la foto de derechos: pantalla, venta de add-ons y gate no se contradicen.
        var catalog = await modules.GetAllAsync(ct);
        var modulesResult = ContractedEntitlementPolicy.EnabledModules(version, catalog);
        if (modulesResult.IsFailure)
            return Result.Failure<AccountSubscriptionResponse>(modulesResult.Error);
        var enabledModules = modulesResult.Value;
        var editionValues = EditionValues.Of(version, catalog);
        if (editionValues.IsFailure)
            return Result.Failure<AccountSubscriptionResponse>(editionValues.Error);

        var planView = new AccountPlanView(
            plan.Code.Value,
            plan.Name,
            subscription.Status.ToString(),
            subscription.BillingCycle.ToString(),
            price?.AmountCents ?? 0,
            price?.Currency ?? DefaultCurrency,
            enabledModules,
            // Sin acceso y se arregla pagando aquí. Una cancelada también está cortada, pero no se renueva desde Account.
            subscription.Status
                is SubscriptionStatus.Suspended
                    or SubscriptionStatus.Expired,
            plan.SalesRank.Value,
            // Misma regla que PlanChangeResolver: sin precio en la edición firmada no se pasa a ese ciclo.
            Enum.GetValues<BillingCycle>()
                .Where(cycle => PlanPricing.ResolveBaseSubscriptionPrice(version, cycle) is not null)
                .Select(cycle => cycle.ToString())
                .ToList()
        );

        var period = new AccountPeriodView(
            subscription.CurrentPeriodStartUtc,
            subscription.CurrentPeriodEndUtc,
            subscription.NextRenewalAtUtc,
            subscription.TrialEndsAtUtc,
            subscription.CancelAtPeriodEnd,
            subscription.CancelledAtUtc
        );

        var includedSeats = PlanVersionEntitlements.GetInt(version, "seats.max", fallback: 0);
        var purchasedSeats = (await seats.GetByTenantIdAsync(query.TenantId, ct)).Count(seat =>
            !DeadSeatStatuses.Contains(seat.Status)
        );

        var definitions = await addOnDefinitions.GetPublishedAsync(ct);
        var owned = await tenantAddOns.GetByTenantIdAsync(query.TenantId, ct);
        var effective = await TenantEligibilityValues.OfAsync(
            editionValues.Value,
            query.TenantId,
            owned,
            overrides,
            addOnDefinitions,
            DateTime.UtcNow,
            ct
        );
        var paused = await capabilities.GetPausedKeysAsync(ct);
        var addOns = BuildAddOns(
            subscription,
            definitions,
            owned,
            new EditionView(enabledModules, effective, catalog),
            subscription.BillingCycle,
            paused
        );

        var nowUtc = DateTime.UtcNow;
        var openCheckout = await seatIntents.GetOpenByTenantAsync(query.TenantId, nowUtc, ct);
        var openAddOnCheckouts = BuildOpenAddOnCheckouts(
            await addOnIntents.ListOpenByTenantAsync(query.TenantId, nowUtc, ct),
            definitions,
            nowUtc
        );

        return Result.Success(
            new AccountSubscriptionResponse(
                planView,
                period,
                PendingPlanChangeProjection.From(subscription),
                new AccountSeatsView(includedSeats, purchasedSeats, includedSeats + purchasedSeats),
                addOns,
                openCheckout is null || !openCheckout.IsOpen(nowUtc)
                    ? null
                    : new AccountOpenSeatCheckoutView(
                        openCheckout.Id,
                        openCheckout.SeatType.ToString(),
                        openCheckout.Quantity,
                        openCheckout.ProratedTotal.Cents,
                        openCheckout.ProratedTotal.Currency,
                        openCheckout.CheckoutUrl!,
                        openCheckout.CheckoutExpiresAtUtc!.Value,
                        openCheckout.CheckoutProvider
                    ),
                openAddOnCheckouts,
                PausedCapabilities(effective, paused, catalog)
            )
        );
    }

    // D-5: lo que la oficina tendría y está en pausa, para avisar sin descuento.
    private static IReadOnlyList<AccountPausedCapabilityView> PausedCapabilities(
        IReadOnlyDictionary<string, string> values,
        IReadOnlySet<string> paused,
        IReadOnlyList<Module> catalog
    )
    {
        if (paused.Count == 0)
            return [];
        return
        [
            .. CapabilityCatalog
                .Pausable(catalog)
                .Where(capability =>
                    paused.Contains(capability.Key)
                    && values.TryGetValue(capability.Key, out var value)
                    && bool.TryParse(value, out var on)
                    && on
                )
                .Select(capability => new AccountPausedCapabilityView(
                    capability.Key,
                    capability.NameEn,
                    capability.NameEs
                )),
        ];
    }

    /// <summary>
    /// Mapea cada intención abierta a su tarjeta en el Account. El display name sale del catálogo publicado
    /// — es el mismo campo que la lista de add-ons usa como respaldo cuando el módulo no tiene etiqueta.
    /// </summary>
    private static IReadOnlyList<AccountOpenAddOnCheckoutView> BuildOpenAddOnCheckouts(
        IReadOnlyList<AddOnPurchaseIntent> intents,
        IReadOnlyList<AddOnDefinition> definitions,
        DateTime nowUtc
    )
    {
        if (intents.Count == 0)
            return [];

        var displayByCode = definitions.ToDictionary(
            definition => definition.Code.Value,
            definition => definition.Name,
            StringComparer.OrdinalIgnoreCase
        );

        var views = new List<AccountOpenAddOnCheckoutView>(intents.Count);
        foreach (var intent in intents)
        {
            // Segunda guardia: el repo ya filtra, pero reusar `IsOpen` evita emitir una tarjeta sin URL.
            if (!intent.IsOpen(nowUtc))
                continue;

            views.Add(
                new AccountOpenAddOnCheckoutView(
                    intent.Id,
                    intent.AddOnCode,
                    displayByCode.GetValueOrDefault(intent.AddOnCode, intent.AddOnCode),
                    intent.Quantity,
                    intent.ProratedTotal.Cents,
                    intent.ProratedTotal.Currency,
                    intent.CheckoutUrl!,
                    intent.CheckoutExpiresAtUtc!.Value,
                    intent.CheckoutProvider,
                    intent.UpgradesTenantAddOnId
                )
            );
        }

        return views;
    }

    /// <summary>
    /// La misma lista blanca que <c>AddOnPurchaseEligibility</c>: fuera de estos estados el guard de compra
    /// rechaza cualquier add-on, así que el read-model no debe pintarlo "Available".
    /// </summary>
    private static readonly SubscriptionStatus[] AddOnPurchasableStatuses =
    [
        SubscriptionStatus.Trialing,
        SubscriptionStatus.Active,
    ];

    private static List<AccountAddOnView> BuildAddOns(
        TenantSubscription subscription,
        IReadOnlyList<AddOnDefinition> definitions,
        IReadOnlyList<TenantAddOn> owned,
        EditionView edition,
        BillingCycle billingCycle,
        IReadOnlySet<string> paused
    )
    {
        // Si la suscripción no está en estado de compra (PastDue, Suspended, Expired…) el POST rechaza con
        // Subscription.CannotPurchaseAddOns, así que ningún add-on sin comprar debe aparecer "Available".
        var baseBlocked = Array.IndexOf(AddOnPurchasableStatuses, subscription.Status) < 0;
        // Un tenant puede tener N instancias del mismo SKU apilable (storage pack × N). Se agrupan por
        // código: el conteo alimenta la UI ("+10 GB × 3") y la primera instancia da fecha de renovación
        // y autoRenew para mostrar en el card. Las N comparten UnitPrice (tier fijo).
        // D-89 (PW-25): el cancelado sigue aquí hasta el fin de lo pagado (sin renovar); el activo va primero.
        var nowUtc = DateTime.UtcNow;
        var activeByCode = owned
            .Where(addOn => addOn.GrantsAccess(nowUtc))
            .OrderBy(addOn => addOn.Status != AddOnStatus.Active)
            .GroupBy(addOn => addOn.AddOnCode, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(group => group.Key, group => group.ToList(), StringComparer.OrdinalIgnoreCase);
        // El guard de compra lee MutexGroup del catálogo (no de TenantAddOn); acá se precalcula una vez para
        // que la evaluación del read-model no dispare queries extra por add-on.
        var mutexGroupByCode = AddOnEligibilityRules.MutexGroupLookupFor(definitions);

        var views = new List<AccountAddOnView>(definitions.Count);
        foreach (var definition in definitions)
        {
            var activeInstances = activeByCode.GetValueOrDefault(definition.Code.Value) ?? [];
            var pausedInstance = activeInstances.Count > 0 ? null : PausedInstance(owned, definition);
            // D-3: lo que solo da algo en pausa no se ofrece; si ya lo tiene, se ve "Paused by TaxOffix".
            if (activeInstances.Count == 0 && pausedInstance is null && definition.IsFullyPausedBy(paused))
                continue;
            var first = activeInstances.FirstOrDefault() ?? pausedInstance;
            // Con el add-on activo vale lo que el tenant paga hoy; si no, lo que costaría comprarlo.
            var catalogPrice = definition.ResolveUnitPrice(billingCycle, quantity: 1);
            var price = first?.UnitPrice ?? (catalogPrice.IsSuccess ? catalogPrice.Value : null);
            var state =
                pausedInstance is not null ? new EligibilityState(AddOnEligibility.Paused)
                : first is not null ? new EligibilityState(AddOnEligibility.Active)
                : AddOnEligibilityRules.IsIncludedInEdition(definition, edition.Modules, edition.Values)
                    ? new EligibilityState(AddOnEligibility.Included)
                : BlockedState(definition, owned, mutexGroupByCode, edition.Values, baseBlocked);
            // Permitir comprar OTRA instancia del mismo SKU solo cuando: el catálogo lo marca apilable, el
            // tenant está en estado comprable y, si el SKU tiene mutex group, el tenant no tiene otro tier
            // del grupo activo (el guard mutex ya protege eso, acá se refleja en el flag UI).
            var canStack =
                definition.AllowMultipleInstances
                && pausedInstance is null
                && !baseBlocked
                && !AddOnEligibilityRules.BlockedByMutex(definition, owned, mutexGroupByCode);

            views.Add(
                new AccountAddOnView(
                    definition.Code.Value,
                    definition.Name,
                    AddOnEligibilityRules.ModulesOf(definition),
                    definition.Description,
                    definition.Category,
                    state.Eligibility,
                    price is null ? null : ToCents(price),
                    price?.Currency,
                    first?.Id,
                    first?.CurrentPeriodEndUtc,
                    first?.AutoRenew,
                    activeInstances.Count,
                    canStack,
                    first?.PendingAddOnCode,
                    first?.TierChangeSkippedReason,
                    AddOnGrants.Of(definition),
                    CatalogLabels.Of(definition, edition.Catalog),
                    state.BlockedReason,
                    state.MissingKey,
                    pausedInstance?.PausedAtUtc,
                    definition.PausedCapabilities(paused)
                )
            );
        }

        return views;
    }

    private static TenantAddOn? PausedInstance(IReadOnlyList<TenantAddOn> owned, AddOnDefinition definition) =>
        owned.FirstOrDefault(addOn =>
            addOn.Status == AddOnStatus.Paused
            && string.Equals(addOn.AddOnCode, definition.Code.Value, StringComparison.OrdinalIgnoreCase)
        );

    // Mismo orden que la compra: grupo excluyente, requisito y estado de la suscripción.
    private static EligibilityState BlockedState(
        AddOnDefinition definition,
        IReadOnlyList<TenantAddOn> owned,
        IReadOnlyDictionary<string, string?> mutexGroupByCode,
        IReadOnlyDictionary<string, string> values,
        bool baseBlocked
    )
    {
        if (AddOnEligibilityRules.BlockedByMutex(definition, owned, mutexGroupByCode))
            return Blocked(AddOnBlockedReason.MutexGroup);
        if (AddOnEligibilityRules.MissingPrerequisite(definition, values) is { } missing)
            return Blocked(AddOnBlockedReason.MissingPrerequisite, missing);
        return baseBlocked
            ? Blocked(AddOnBlockedReason.SubscriptionStatus)
            : new EligibilityState(AddOnEligibility.Available);
    }

    private static EligibilityState Blocked(string reason, string? missingKey = null) =>
        new(AddOnEligibility.Blocked, reason, missingKey);

    // Estado del add-on para la oficina y, si está bloqueado, el motivo.
    private sealed record EligibilityState(string Eligibility, string? BlockedReason = null, string? MissingKey = null);

    private static long ToCents(Money amount) => (long)Math.Round(amount.Amount * 100m, MidpointRounding.AwayFromZero);

    // Lo que tiene la oficina: módulos de la edición, valores efectivos por clave y catálogo (textos de los add-ons).
    private sealed record EditionView(
        IReadOnlyList<string> Modules,
        IReadOnlyDictionary<string, string> Values,
        IReadOnlyCollection<Module> Catalog
    );
}

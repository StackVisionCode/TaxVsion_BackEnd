namespace TaxVision.Subscription.Application.Subscriptions.Queries;

/// <summary>
/// Todo lo que el Account necesita de Subscription en una sola llamada. Los asientos USADOS no están acá:
/// solo Auth sabe cuántos usuarios activos hay, así que el front compone con <c>GET /auth/tenants/limits</c>.
/// </summary>
public sealed record AccountSubscriptionResponse(
    AccountPlanView Plan,
    AccountPeriodView Period,
    PendingPlanChangeResponse? PendingPlanChange,
    AccountSeatsView Seats,
    IReadOnlyList<AccountAddOnView> AddOns,
    AccountOpenSeatCheckoutView? OpenSeatCheckout,
    IReadOnlyList<AccountOpenAddOnCheckoutView> OpenAddOnCheckouts,
    /// <summary>Capacidades que la oficina tendría y TaxOffix tiene en pausa (aviso sin descuento).</summary>
    IReadOnlyList<AccountPausedCapabilityView>? PausedCapabilities = null
);

/// <summary>Capacidad en pausa con su nombre en/es.</summary>
public sealed record AccountPausedCapabilityView(string Key, string NameEn, string NameEs);

/// <summary>
/// El plan tal como se CONTRATÓ (la versión que firmó el tenant), no la publicada hoy: si el catálogo
/// cambió de precio o de límites, el tenant sigue con lo suyo hasta que renueve o cambie de plan.
/// </summary>
public sealed record AccountPlanView(
    string Code,
    string Name,
    string Status,
    string BillingCycle,
    long CurrentCyclePriceCents,
    string Currency,
    IReadOnlyList<string> EnabledModules,
    bool BillingAccessBlocked,
    // F8: rango de venta del plan contratado (aditivo), aunque ya no esté a la venta.
    int Rank = 0,
    // D6: ciclos con precio en la edición firmada; el landing solo ofrece pasar a uno de estos.
    IReadOnlyList<string>? BillingCycles = null
);

/// <summary>Período vigente y las fechas que la pantalla usa para decir cuándo se cobra o cuándo se corta.</summary>
public sealed record AccountPeriodView(
    DateTime CurrentPeriodStartUtc,
    DateTime CurrentPeriodEndUtc,
    DateTime? NextRenewalAtUtc,
    DateTime? TrialEndsAtUtc,
    /// <summary>Cancelación programada: el acceso llega hasta <c>CurrentPeriodEndUtc</c> y se puede deshacer.</summary>
    bool CancelAtPeriodEnd,
    DateTime? CancelledAtUtc
);

/// <summary>
/// Compra de asientos que quedó a medias y todavía se puede pagar. Mientras exista, pedir otra distinta se
/// rechaza (evita dos cobros en vuelo), así que la pantalla ofrece retomar esta.
/// </summary>
public sealed record AccountOpenSeatCheckoutView(
    Guid IntentId,
    string SeatType,
    int Quantity,
    long TotalCents,
    string Currency,
    string CheckoutUrl,
    DateTime ExpiresAtUtc,
    // Con qué proveedor se abrió (Stripe | PayPal); null en las de antes.
    string? CheckoutProvider = null
);

/// <summary>
/// Compra de un add-on que quedó a medias y todavía se puede pagar. A diferencia de los asientos puede
/// haber varias a la vez (una por <c>AddOnCode</c>), así que la vista las entrega como lista: la pantalla
/// pinta una tarjeta por cada una para que el usuario pueda retomar o cancelar aunque el navegador haya
/// perdido la referencia a la intención.
/// </summary>
public sealed record AccountOpenAddOnCheckoutView(
    Guid IntentId,
    string AddOnCode,
    string AddOnDisplayName,
    int Quantity,
    long TotalCents,
    string Currency,
    string CheckoutUrl,
    DateTime ExpiresAtUtc,
    // Con qué proveedor se abrió (Stripe | PayPal); null en las de antes.
    string? CheckoutProvider = null,
    // Paquete que sube, si es un cambio de tamaño: se reabre con el otro proveedor por esa vía.
    Guid? UpgradesTenantAddOnId = null
);

/// <summary>Asientos que paga el tenant: los que trae el plan más los comprados aparte.</summary>
public sealed record AccountSeatsView(int IncludedInPlan, int Purchased, int Total);

/// <summary>Estado de un add-on del catálogo para ESTE tenant.</summary>
public static class AddOnEligibility
{
    /// <summary>El plan contratado ya trae sus módulos: no hay nada que comprar.</summary>
    public const string Included = "Included";

    /// <summary>Comprado y vigente.</summary>
    public const string Active = "Active";

    /// <summary>Se puede comprar.</summary>
    public const string Available = "Available";

    /// <summary>Hay otro add-on activo del mismo <c>MutexGroup</c> (p. ej. ya tiene Storage +10 GB y pide +5 GB):
    /// la compra la rechaza <c>AddOn.MutexGroupConflict</c>, así que el read-model lo expone así para que la
    /// pantalla NO pinte botón de comprar.</summary>
    public const string Blocked = "Blocked";

    /// <summary>Lo tiene, pero TaxOffix pausó lo que da: no se cobra y su fecha corre al reanudar.</summary>
    public const string Paused = "Paused";
}

/// <summary>Por qué un add-on sale <see cref="AddOnEligibility.Blocked"/>; se evalúa en este orden.</summary>
public static class AddOnBlockedReason
{
    /// <summary>Otro add-on activo del mismo grupo excluyente.</summary>
    public const string MutexGroup = "MutexGroup";

    /// <summary>Falta el módulo o la función que usa; la clave va en <c>MissingKey</c>.</summary>
    public const string MissingPrerequisite = "MissingPrerequisite";

    /// <summary>La suscripción no permite compras (PastDue, Suspended, Expired…).</summary>
    public const string SubscriptionStatus = "SubscriptionStatus";
}

/// <summary>
/// Un add-on del catálogo visto desde este tenant. <paramref name="UnitAmountCents"/> es null cuando el
/// add-on no tiene precio para el ciclo de facturación del tenant; los campos del final solo vienen con
/// <see cref="AddOnEligibility.Active"/>.
/// </summary>
/// <param name="Modules">
/// Los <c>module.*</c> que habilita este add-on, para que el frontend lo NOMBRE con el mismo
/// diccionario que usa la pantalla de Plan (`MODULE_LABELS`, con es/en) en vez de con
/// <paramref name="Name"/>, que viene del catálogo en la base y solo existe en español.
///
/// Tener dos fuentes de nombre para lo mismo hacía que el Account mostrara "Correo" en Add-ons y
/// "Integrated email" en Plan, para el MISMO módulo.
/// </param>
public sealed record AccountAddOnView(
    string Code,
    string Name,
    IReadOnlyList<string> Modules,
    string Description,
    string Category,
    string Eligibility,
    long? UnitAmountCents,
    string? Currency,
    Guid? TenantAddOnId,
    DateTime? CurrentPeriodEndUtc,
    bool? AutoRenew,
    /// <summary>Cuántas instancias activas tiene el tenant de este SKU (storage packs son apilables).
    /// 0 cuando no hay ninguna; 1 cuando el add-on no admite múltiples.</summary>
    int ActiveQuantity,
    /// <summary>Si el tenant puede comprar OTRA instancia del mismo SKU. Para storage packs es true cuando
    /// el status no bloquea compras; para add-ons de módulo es false.</summary>
    bool CanStack,
    /// <summary>Tamaño al que pasa en la renovación (bajada programada); null si no hay cambio.</summary>
    string? PendingTierChangeCode = null,
    /// <summary>Por qué no se aplicó la última bajada programada (p. ej. <c>storage_would_overflow</c>).</summary>
    string? TierChangeSkippedReason = null,
    /// <summary>F9/F10: lo que concede por unidad (clave, cantidad y regla).</summary>
    IReadOnlyList<TaxVision.Subscription.Application.AddOns.Queries.AddOnGrantResponse>? Grants = null,
    /// <summary>F10: nombre y descripción en/es servidos por la API.</summary>
    BuildingBlocks.Entitlements.EntitlementLabels? Labels = null,
    /// <summary>Motivo del bloqueo (<see cref="AddOnBlockedReason"/>); null salvo con <see cref="AddOnEligibility.Blocked"/>.</summary>
    string? BlockedReason = null,
    /// <summary>Clave que falta (p. ej. <c>module.financial_insights</c>) cuando el motivo es MissingPrerequisite.</summary>
    string? MissingKey = null,
    /// <summary>Desde cuándo está en pausa; null si no lo está.</summary>
    DateTime? PausedAtUtc = null,
    /// <summary>Partes del add-on en pausa ("Coming soon"); vacío si no hay.</summary>
    IReadOnlyList<string>? ComingSoonKeys = null
);

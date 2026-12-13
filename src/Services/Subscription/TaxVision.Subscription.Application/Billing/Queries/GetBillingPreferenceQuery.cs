using TaxVision.Subscription.Application.Abstractions;

namespace TaxVision.Subscription.Application.Billing.Queries;

public sealed record GetBillingPreferenceQuery(Guid TenantId);

public sealed record BillingPreferenceResponse(
    string Mode,
    string? ProviderCode,
    bool HasActiveMandate,
    DateTime? AcceptedAtUtc,
    long? AgreedAmountCents,
    string? AgreedCurrency,
    string? AgreedCadence,
    string? ConsentTextVersion
)
{
    /// <summary>Tarjeta guardada para el cobro automático; null si no hay o si Pagos no contesta.</summary>
    public SavedCard? DefaultPaymentMethod { get; init; }
}

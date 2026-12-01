using BuildingBlocks.Messaging.SubscriptionIntegrationEvents;

namespace TaxVision.FinancialInsights.Infrastructure.Quotas;

/// <summary>
/// Inv. 08 F3: el cupo vendible de FinancialInsights siempre se hace cumplir (los documentos con IA se reservan antes de llamar al modelo y se niegan sin cuota); no tiene interruptor. Se anuncia
/// como <c>Enforce</c> al arrancar para que Subscription deje publicar sus add-ons.
/// </summary>
public static class FinancialInsightsQuotaModes
{
    /// <summary>Desde cuándo el modo es este (fijo: no cambia).</summary>
    public static readonly DateTime EnforcedSinceUtc = new(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc);

    public static QuotaModeAnnouncement[] Current { get; } =
    [
        new(
            "financial.documents_per_month",
            "FinancialInsights",
            QuotaEnforcementModeChangedIntegrationEvent.Enforce,
            EnforcedSinceUtc
        ),
    ];
}

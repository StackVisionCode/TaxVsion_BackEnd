using BuildingBlocks.Messaging.SubscriptionIntegrationEvents;
using TaxVision.Mobile.Domain.Access;

namespace TaxVision.Mobile.Application.Access.Policy;

/// <summary>
/// Modo con que Mobile hace cumplir el acceso a la app del cliente, para la proyección de Subscription (como los
/// demás servicios). Al arrancar se publica el vigente (sin fila, Enforce); al cambiarlo, el handler publica el nuevo.
/// </summary>
public sealed class MobileQuotaModeSource(IMobileAppAccessPolicyRepository policies) : IQuotaModeSource
{
    public const string Owner = "Mobile";

    /// <summary>Desde cuándo rige el valor inicial aprobado (Enforce) si nadie lo cambió.</summary>
    public static readonly DateTime DefaultModeSinceUtc = new(2026, 11, 30, 0, 0, 0, DateTimeKind.Utc);

    public async Task<IReadOnlyList<QuotaModeAnnouncement>> CurrentAsync(CancellationToken ct)
    {
        var stored = await policies.GetAsync(ct);
        var mode = stored?.Mode ?? MobileAppAccessMode.Enforce;
        return
        [
            new(MobileAppAccess.EntitlementKey, Owner, mode.ToString(), stored?.UpdatedAtUtc ?? DefaultModeSinceUtc),
        ];
    }

    public static QuotaEnforcementModeChangedIntegrationEvent Announcement(
        MobileAppAccessMode mode,
        DateTime changedAtUtc
    ) =>
        QuotaEnforcementModeChangedIntegrationEvent.For(
            MobileAppAccess.EntitlementKey,
            Owner,
            mode.ToString(),
            changedAtUtc
        );
}

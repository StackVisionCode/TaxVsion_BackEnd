using BuildingBlocks.Messaging.SubscriptionIntegrationEvents;
using TaxVision.Auth.Application.Abstractions;
using TaxVision.Auth.Domain.ApplicationAccess;

namespace TaxVision.Auth.Application.ApplicationAccess.PortalAccounts;

/// <summary>
/// Inv. 08 F3: cupos vendibles de Auth para Subscription. Clientes con acceso según su interruptor (sin fila, Enforce);
/// asientos del equipo, siempre Enforce (PlanGuard). Al arrancar se publican los dos; al cambiar el interruptor, el nuevo.
/// </summary>
public sealed class AuthQuotaModeSource(IPlatformApplicationAccessPolicyRepository policies) : IQuotaModeSource
{
    public const string Owner = "Auth";
    public const string SeatsKey = "seats.max";

    /// <summary>Desde cuándo los asientos se hacen cumplir siempre (fijo).</summary>
    public static readonly DateTime SeatsEnforcedSinceUtc = new(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc);

    public async Task<IReadOnlyList<QuotaModeAnnouncement>> CurrentAsync(CancellationToken ct)
    {
        var stored = await policies.GetAsync(ct);
        var mode = stored?.PortalAccountLimitMode ?? ApplicationAccessMode.Enforce;
        return
        [
            new(PortalAccountLimitGuard.Key, Owner, mode.ToString(), stored?.UpdatedAtUtc ?? DateTime.UnixEpoch),
            new(SeatsKey, Owner, QuotaEnforcementModeChangedIntegrationEvent.Enforce, SeatsEnforcedSinceUtc),
        ];
    }

    public static QuotaEnforcementModeChangedIntegrationEvent Announcement(
        ApplicationAccessMode mode,
        DateTime changedAtUtc
    ) =>
        QuotaEnforcementModeChangedIntegrationEvent.For(
            PortalAccountLimitGuard.Key,
            Owner,
            mode.ToString(),
            changedAtUtc
        );
}

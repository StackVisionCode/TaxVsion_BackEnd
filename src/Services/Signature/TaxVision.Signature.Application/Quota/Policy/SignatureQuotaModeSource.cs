using BuildingBlocks.Messaging.SubscriptionIntegrationEvents;
using TaxVision.Signature.Domain.Quota;

namespace TaxVision.Signature.Application.Quota.Policy;

/// <summary>
/// Inv. 08 F3: modo de la cuota de firmas para Subscription. Al arrancar se publica el vigente (sin fila, el valor
/// aprobado: Enforce); al cambiarlo, el handler publica el nuevo.
/// </summary>
public sealed class SignatureQuotaModeSource(ISignatureQuotaPolicyRepository policies) : IQuotaModeSource
{
    public const string Key = "signature.requests_per_period";
    public const string Owner = "Signature";

    public async Task<IReadOnlyList<QuotaModeAnnouncement>> CurrentAsync(CancellationToken ct)
    {
        var stored = await policies.GetAsync(ct);
        var mode = stored?.Mode ?? SignatureQuotaPolicy.CreateDefault(DateTime.UnixEpoch).Mode;
        return [new(Key, Owner, mode.ToString(), stored?.UpdatedAtUtc ?? SignatureQuotaPolicy.DefaultModeSinceUtc)];
    }

    public static QuotaEnforcementModeChangedIntegrationEvent Announcement(
        SignatureQuotaMode mode,
        DateTime changedAtUtc
    ) => QuotaEnforcementModeChangedIntegrationEvent.For(Key, Owner, mode.ToString(), changedAtUtc);
}

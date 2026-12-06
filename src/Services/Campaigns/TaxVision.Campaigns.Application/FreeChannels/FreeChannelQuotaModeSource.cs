using BuildingBlocks.Messaging.SubscriptionIntegrationEvents;
using TaxVision.Campaigns.Application.FreeChannels.Abstractions;
using TaxVision.Campaigns.Domain.FreeChannels;

namespace TaxVision.Campaigns.Application.FreeChannels;

/// <summary>
/// Inv. 08 F3: modo de los cupos de Push e In-App para Subscription (<c>Measure</c> o <c>Enforce</c>, el de la política
/// de plataforma). Al arrancar se publica el vigente (sin fila, el aprobado: Measure); al cambiarlo, el handler de la
/// política publica el nuevo.
/// </summary>
public sealed class FreeChannelQuotaModeSource(IFreeChannelPolicyRepository policies) : IQuotaModeSource
{
    public const string Owner = "Campaigns";

    /// <summary>Desde cuándo rige el modo aprobado cuando la política nunca se cambió.</summary>
    public static readonly DateTime DefaultModeSinceUtc = new(2026, 11, 29, 0, 0, 0, DateTimeKind.Utc);

    private static readonly string[] Keys =
    [
        FreeChannelEntitlementKeys.PushRecipientsPerPeriod,
        FreeChannelEntitlementKeys.InAppRecipientsPerPeriod,
    ];

    public async Task<IReadOnlyList<QuotaModeAnnouncement>> CurrentAsync(CancellationToken ct)
    {
        var stored = await policies.GetAsync(ct);
        var mode = stored?.Mode ?? FreeChannelPolicy.CreateDefault(DateTime.UnixEpoch).Mode;
        var since = stored?.UpdatedAtUtc ?? DefaultModeSinceUtc;
        return [.. Keys.Select(key => new QuotaModeAnnouncement(key, Owner, mode.ToString(), since))];
    }

    /// <summary>El aviso de cada cupo con el modo nuevo.</summary>
    public static IEnumerable<QuotaEnforcementModeChangedIntegrationEvent> Announcements(
        FreeChannelsMode mode,
        DateTime changedAtUtc
    ) => Keys.Select(key => QuotaEnforcementModeChangedIntegrationEvent.For(key, Owner, mode.ToString(), changedAtUtc));
}

using BuildingBlocks.Messaging.SubscriptionIntegrationEvents;
using TaxVision.Connectors.Domain.Accounts;

namespace TaxVision.Connectors.Application.Accounts.QuotaPolicy;

/// <summary>
/// Inv. 08 F3: modo del tope de buzones para Subscription. Al arrancar se publica el vigente (sin fila, el aprobado:
/// Enforce); al cambiarlo, el handler publica el nuevo.
/// </summary>
public sealed class MailboxQuotaModeSource(IMailboxQuotaPolicyRepository policies) : IQuotaModeSource
{
    public const string Key = "email.max_connected_mailboxes";
    public const string Owner = "Connectors";

    public async Task<IReadOnlyList<QuotaModeAnnouncement>> CurrentAsync(CancellationToken ct)
    {
        var stored = await policies.GetAsync(ct);
        var mode = stored?.Mode ?? MailboxQuotaPolicy.CreateDefault(DateTime.UnixEpoch).Mode;
        return [new(Key, Owner, mode.ToString(), stored?.UpdatedAtUtc ?? MailboxQuotaPolicy.DefaultModeSinceUtc)];
    }

    public static QuotaEnforcementModeChangedIntegrationEvent Announcement(
        MailboxCapacityMode mode,
        DateTime changedAtUtc
    ) => QuotaEnforcementModeChangedIntegrationEvent.For(Key, Owner, mode.ToString(), changedAtUtc);
}

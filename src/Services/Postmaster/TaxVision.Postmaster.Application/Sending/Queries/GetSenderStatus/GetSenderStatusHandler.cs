using BuildingBlocks.RateLimiting;
using TaxVision.Postmaster.Application.Abstractions;
using TaxVision.Postmaster.Application.Consumers;
using TaxVision.Postmaster.Domain.Projections;

namespace TaxVision.Postmaster.Application.Sending.Queries.GetSenderStatus;

/// <summary>Todo sale de proyecciones locales: sin llamadas a Connectors ni a Subscription.</summary>
public static class GetSenderStatusHandler
{
    private static readonly TimeSpan Window = TimeSpan.FromDays(30);

    public static async Task<SenderStatusDto> Handle(
        GetSenderStatusQuery query,
        IConnectedMailboxRepository mailboxes,
        ITenantEntitlementModulesReader modules,
        ISentMessageRepository sentMessages,
        CancellationToken ct
    )
    {
        var office = await mailboxes.ListOfficeMailboxesAsync(query.TenantId, ct);
        var counts = await sentMessages.CountByDecisionReasonAsync(query.TenantId, query.NowUtc - Window, ct);
        var hasModule = await modules.HasModuleAsync(
            query.TenantId,
            NotificationsEmailSendRequestedConsumer.EmailModule,
            ct
        );
        var (current, needsChoice) = SendingMailbox(office);
        return new SenderStatusDto(
            hasModule,
            current is null ? null : ToDto(current),
            needsChoice,
            [.. office.Select(ToDto)],
            counts
        );
    }

    // El elegido (aunque esté caído: la tarjeta pide reautorizarlo); sin elección, el único activo.
    private static (ConnectedMailbox? Current, bool NeedsChoice) SendingMailbox(IReadOnlyList<ConnectedMailbox> office)
    {
        if (office.FirstOrDefault(m => m.IsDefaultSender) is { } chosen)
            return (chosen, false);
        var active = office.Where(m => m.IsActive).ToList();
        return active.Count == 1 ? (active[0], false) : (null, active.Count > 1);
    }

    private static SenderMailboxDto ToDto(ConnectedMailbox mailbox) =>
        new(
            mailbox.AccountId,
            mailbox.FromAddress,
            mailbox.ProviderCode,
            mailbox.IsActive ? "Active" : "Disconnected",
            mailbox.IsDefaultSender
        );
}

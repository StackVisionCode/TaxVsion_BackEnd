using BuildingBlocks.Persistence;
using TaxVision.Postmaster.Application.Abstractions;
using TaxVision.Postmaster.Domain.Projections;
using TaxVision.Postmaster.Domain.Sending;
using TaxVision.Postmaster.Domain.ValueObjects;

namespace TaxVision.Postmaster.Application.Sending.Commands.ReconcileUnknownOutcomes;

/// <summary>
/// Resuelve los envíos por el buzón que quedaron «sin confirmar»: si Connectors los encuentra en enviados pasan a
/// enviados; si no, a «no enviado». Nunca reenvía (INV-6). Solo Gmail y Graph se pueden buscar; un SMTP manual queda
/// sin confirmar. Devuelve cuántos se resolvieron.
/// </summary>
public static class ReconcileUnknownOutcomesHandler
{
    private static readonly string[] SearchableProviders = ["gmail", "graph"];

    public static async Task<int> Handle(
        ReconcileUnknownOutcomesCommand command,
        ISentMessageRepository sentMessages,
        IConnectedMailboxRepository mailboxes,
        IConnectorsMessageLookup lookup,
        IUnitOfWork unitOfWork,
        CancellationToken ct
    )
    {
        var pending = await sentMessages.ListUnconfirmedMailboxSendsAsync(
            command.SinceUtc,
            SearchableProviders,
            Math.Max(1, command.MaxPerRun),
            ct
        );
        var resolved = 0;
        foreach (var message in pending)
            if (await ReconcileAsync(message, mailboxes, lookup, command.NowUtc, ct))
                resolved++;

        if (resolved > 0)
            await unitOfWork.SaveChangesAsync(ct);
        return resolved;
    }

    private static async Task<bool> ReconcileAsync(
        SentMessage message,
        IConnectedMailboxRepository mailboxes,
        IConnectorsMessageLookup lookup,
        DateTime nowUtc,
        CancellationToken ct
    )
    {
        var mailbox = await FindMailboxAsync(message, mailboxes, ct);
        if (mailbox is null)
            return false;

        var messageId = message.InternetMessageId ?? OurMessageId.For(message.Id, message.FromAddress).ToString();
        var outcome = await lookup.LookupAsync(message.TenantId, mailbox.AccountId, messageId, ct);
        return outcome switch
        {
            MessageLookupOutcome.Found => message.ConfirmSentByReconciliation(nowUtc).IsSuccess,
            MessageLookupOutcome.NotFound => message.ConfirmNotSentByReconciliation(nowUtc).IsSuccess,
            _ => false,
        };
    }

    // El buzón que lo firmó: misma oficina y misma dirección.
    private static async Task<ConnectedMailbox?> FindMailboxAsync(
        SentMessage message,
        IConnectedMailboxRepository mailboxes,
        CancellationToken ct
    ) =>
        (await mailboxes.ListOfficeMailboxesAsync(message.TenantId, ct)).FirstOrDefault(m =>
            string.Equals(m.FromAddress, message.FromAddress, StringComparison.OrdinalIgnoreCase)
        );
}

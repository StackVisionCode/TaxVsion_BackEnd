using BuildingBlocks.Messaging.PlatformIntegrationEvents;
using BuildingBlocks.Results;
using Microsoft.Extensions.Logging;
using TaxVision.Correspondence.Application.Abstractions;
using TaxVision.Correspondence.Application.Compose;
using TaxVision.Correspondence.Application.Files;
using TaxVision.Correspondence.Application.Platform;
using Wolverine;
using Wolverine.Attributes;

namespace TaxVision.Correspondence.Application.Backfill;

/// <summary>
/// Backfill de File Library: re-declara a CloudStorage los adjuntos de cada enviado de la oficina
/// (<c>email_message</c>/<c>outgoing_attachment</c>) y los entrantes ya guardados
/// (<c>incoming_email</c>/<c>incoming_attachment</c>). En seco por defecto: solo cuenta. Idempotente. Los borradores
/// no. El motivo es obligatorio.
/// </summary>
public sealed record RedeclareFileSourcesCommand(
    Guid TenantId,
    bool DryRun,
    string Reason,
    PlatformOperatorStamp? Operator = null
);

/// <param name="ResourcesScanned">Enviados y correos recibidos con algún adjunto que declarar.</param>
public sealed record RedeclareFileSourcesReport(bool DryRun, int ResourcesScanned, int FilesDeclared);

/// <summary>Páginas de correos; cada página publica en su propia transacción con outbox. No modifica correos.</summary>
public static class RedeclareFileSourcesHandler
{
    public const int PageSize = 500;
    public const int MinReasonLength = 10;
    public const int MaxReasonLength = 500;

    // Sin transacción del handler: el registro sale al final con el bus, solo con los conteos.
    [NonTransactional]
    public static async Task<Result<RedeclareFileSourcesReport>> Handle(
        RedeclareFileSourcesCommand command,
        IDraftRepository drafts,
        IIncomingEmailRepository incomingEmails,
        IOutboxUnit outboxUnit,
        IMessageBus bus,
        ILogger<RedeclareFileSourcesCommand> logger,
        CancellationToken ct
    )
    {
        var result = await RunAsync(command, drafts, incomingEmails, outboxUnit, logger, ct);
        if (result.IsSuccess)
            await CorrespondenceOperatorAudit.RecordRepairAsync(
                bus,
                command.Operator,
                CorrespondenceOperatorAudit.FileSourcesRedeclared,
                CorrespondenceOperatorAudit.RepairResource,
                command.TenantId.ToString(),
                command.TenantId,
                command.Reason,
                new
                {
                    result.Value.DryRun,
                    result.Value.ResourcesScanned,
                    result.Value.FilesDeclared,
                },
                logger
            );
        return result;
    }

    private static async Task<Result<RedeclareFileSourcesReport>> RunAsync(
        RedeclareFileSourcesCommand command,
        IDraftRepository drafts,
        IIncomingEmailRepository incomingEmails,
        IOutboxUnit outboxUnit,
        ILogger<RedeclareFileSourcesCommand> logger,
        CancellationToken ct
    )
    {
        // Se valida antes de tocar datos.
        if (command.TenantId == Guid.Empty)
            return Result.Failure<RedeclareFileSourcesReport>(new Error("Validation.Failed", "tenantId is required."));
        var reason = command.Reason?.Trim() ?? "";
        if (reason.Length is < MinReasonLength or > MaxReasonLength)
            return Result.Failure<RedeclareFileSourcesReport>(
                new Error(
                    "Validation.Failed",
                    $"A reason of {MinReasonLength} to {MaxReasonLength} characters is required."
                )
            );

        logger.LogInformation(
            "File source redeclaration requested for tenant {TenantId} (dryRun {DryRun}). Reason: {Reason}",
            command.TenantId,
            command.DryRun,
            reason
        );
        var correlationId = Guid.NewGuid().ToString("N");
        var sent = await RedeclareAsync(
            command,
            outboxUnit,
            skip => drafts.ListSentWithAttachmentsAsync(command.TenantId, skip, PageSize, ct),
            draft => draft.Attachments.Count,
            (bus, draft) => SendDraftHandler.PublishAttachmentSourcesAsync(bus, draft, correlationId),
            ct
        );
        var incoming = await RedeclareAsync(
            command,
            outboxUnit,
            skip => incomingEmails.ListWithStoredAttachmentsAsync(command.TenantId, skip, PageSize, ct),
            email => email.Attachments.Count(a => a.CloudStorageFileId is not null),
            (bus, email) => IncomingFileSource.PublishAsync(bus, email, correlationId),
            ct
        );

        logger.LogInformation(
            "File source redeclaration for tenant {TenantId} (dry run: {DryRun}): {Sent} sent and {Incoming} received emails, {Declared} files.",
            command.TenantId,
            command.DryRun,
            sent.Scanned,
            incoming.Scanned,
            sent.Declared + incoming.Declared
        );
        return Result.Success(
            new RedeclareFileSourcesReport(
                command.DryRun,
                sent.Scanned + incoming.Scanned,
                sent.Declared + incoming.Declared
            )
        );
    }

    // En seco solo cuenta; en real, un outbox por página.
    private static async Task<(int Scanned, int Declared)> RedeclareAsync<T>(
        RedeclareFileSourcesCommand command,
        IOutboxUnit outboxUnit,
        Func<int, Task<IReadOnlyList<T>>> pageAt,
        Func<T, int> filesOf,
        Func<IMessageBus, T, Task> publish,
        CancellationToken ct
    )
    {
        var scanned = 0;
        var declared = 0;
        for (var skip = 0; ; skip += PageSize)
        {
            var page = await pageAt(skip);
            scanned += page.Count;
            declared += page.Sum(filesOf);
            if (!command.DryRun && page.Count > 0)
                await outboxUnit.RunAsync(
                    async (bus, _) =>
                    {
                        foreach (var item in page)
                            await publish(bus, item);
                        return true;
                    },
                    ct
                );
            if (page.Count < PageSize)
                break;
        }
        return (scanned, declared);
    }
}

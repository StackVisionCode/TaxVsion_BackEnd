using BuildingBlocks.Messaging.PlatformIntegrationEvents;
using BuildingBlocks.Persistence;
using BuildingBlocks.Platform.OperatorAudit;
using BuildingBlocks.Results;
using TaxVision.CloudStorage.Application.Abstractions;
using TaxVision.CloudStorage.Application.Platform;
using TaxVision.CloudStorage.Domain.Files;
using TaxVision.CloudStorage.Domain.Moderation;
using TaxVision.CloudStorage.Domain.Sharing;
using Wolverine;

namespace TaxVision.CloudStorage.Application.Moderation;

/// <summary>PC-20: un archivo encontrado para bloquearlo, con lo que se puede hacer con él.</summary>
public sealed record ModerationFileView(ContentReviewItemView File, bool CanBlock, bool CanUndo)
{
    public static ModerationFileView From(FileObject file, IReadOnlyList<ModerationCase> cases) =>
        new(
            ContentReviewItemView.From(file, cases.FirstOrDefault(c => c.TenantId == file.TenantId)),
            CanBlock: !EvidenceBlocks.IsPreserved(file)
                && file.EffectiveStatus
                    is not (FileStatus.PendingUpload or FileStatus.PendingScan or FileStatus.Scanning),
            CanUndo: file.EvidenceBlockedAtUtc is not null && !EvidenceBlocks.HasNcmecReport(cases)
        );
}

/// <summary>
/// PC-20 (D-106): busca un archivo por oficina e id, o por el enlace de una denuncia (compartido, de descarga o
/// cualquiera que lleve el id). Pide ticket y queda en la auditoría de operadores.
/// </summary>
public sealed record FindModerationFileQuery(
    Guid? TenantId,
    Guid? FileId,
    string? Link,
    PlatformOperatorStamp? Operator = null,
    string? TicketId = null
);

public static class FindModerationFileHandler
{
    public static async Task<Result<ModerationFileView>> Handle(
        FindModerationFileQuery query,
        IModerationFileLookup lookup,
        IFileObjectRepository files,
        IShareLinkRepository shares,
        IModerationCaseRepository cases,
        IMessageBus bus,
        CancellationToken ct
    )
    {
        if (PlatformTicket.Normalize(query.TicketId) is null)
            return Result.Failure<ModerationFileView>(PlatformTicket.Required);

        var located = string.IsNullOrWhiteSpace(query.Link)
            ? await LocateByIdAsync(query, lookup, ct)
            : await LocateByLinkAsync(query.Link, lookup, shares, ct);
        if (located.IsFailure)
            return Result.Failure<ModerationFileView>(located.Error);
        // Con oficina y enlace a la vez, tienen que coincidir.
        if (query.TenantId is { } tenant && tenant != located.Value.TenantId)
            return Result.Failure<ModerationFileView>(FileErrors.NotFound);

        var file = await files.GetAsync(located.Value.TenantId, located.Value.FileId, ct);
        if (file is null)
            return Result.Failure<ModerationFileView>(FileErrors.NotFound);

        var operatorAudit = CloudStorageOperatorAudit.Build(
            query.Operator,
            CloudStorageOperatorAudit.ModerationFileFound,
            CloudStorageOperatorAudit.FileResource,
            file.Id.ToString(),
            file.TenantId,
            sensitiveRead: true
        );
        if (operatorAudit.IsFailure)
            return Result.Failure<ModerationFileView>(operatorAudit.Error);
        await CloudStorageOperatorAudit.PublishAsync(bus, operatorAudit.Value);

        return Result.Success(ModerationFileView.From(file, await cases.ListForFilesAsync([file.Id], ct)));
    }

    private static async Task<Result<(Guid TenantId, Guid FileId)>> LocateByIdAsync(
        FindModerationFileQuery query,
        IModerationFileLookup lookup,
        CancellationToken ct
    )
    {
        if (query.FileId is not { } fileId)
            return Result.Failure<(Guid, Guid)>(FileErrors.NotFound);
        var tenantId = query.TenantId ?? await lookup.FindTenantAsync(fileId, ct);
        return tenantId is { } found
            ? Result.Success((found, fileId))
            : Result.Failure<(Guid, Guid)>(FileErrors.NotFound);
    }

    private static async Task<Result<(Guid TenantId, Guid FileId)>> LocateByLinkAsync(
        string link,
        IModerationFileLookup lookup,
        IShareLinkRepository shares,
        CancellationToken ct
    )
    {
        var clues = ModerationLinkClues.Read(link);
        foreach (var token in clues.ShareTokens)
        {
            if (await shares.GetByTokenHashAsync(ShareToken.HashOf(token), ct) is not { } share)
                continue;
            return share.ResourceType == ShareResourceType.File
                ? Result.Success((share.TenantId, share.ResourceId))
                : Result.Failure<(Guid, Guid)>(ContentModerationErrors.FolderLink);
        }
        foreach (var id in clues.Ids)
        {
            if (await lookup.FindTenantAsync(id, ct) is { } tenantId)
                return Result.Success((tenantId, id));
        }
        return Result.Failure<(Guid, Guid)>(FileErrors.NotFound);
    }
}

/// <summary>Lo que sirve de un enlace pegado: posibles tokens de enlace compartido e ids.</summary>
public sealed record ModerationLinkClues(IReadOnlyList<string> ShareTokens, IReadOnlyList<Guid> Ids)
{
    // 32 bytes en base64url.
    private const int ShareTokenLength = 43;
    private const int MaxLinkLength = 4096;

    public static ModerationLinkClues Read(string link)
    {
        var text = link.Length > MaxLinkLength ? link[..MaxLinkLength] : link;
        var parts = new string(text.Select(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' ? c : ' ').ToArray())
            .Split(' ', StringSplitOptions.RemoveEmptyEntries)
            .Distinct(StringComparer.Ordinal)
            .ToList();
        return new ModerationLinkClues(
            parts.Where(part => part.Length == ShareTokenLength).ToList(),
            parts
                .Select(part => Guid.TryParse(part, out var id) ? id : Guid.Empty)
                .Where(id => id != Guid.Empty)
                .ToList()
        );
    }
}

/// <summary>
/// PC-20 (D-106): bloquea y conserva como prueba cualquier archivo, aunque esté disponible. Abre el caso con el ticket;
/// el reporte a NCMEC se empieza después. No avisa a la oficina ni a quien lo subió.
/// </summary>
public sealed record BlockFileAsEvidenceCommand(
    Guid TenantId,
    Guid FileId,
    Guid ActorId,
    string? Reason,
    RequestAuditContext Audit,
    PlatformOperatorStamp? Operator = null,
    string? TicketId = null
);

public static class BlockFileAsEvidenceHandler
{
    public static async Task<Result<ModerationFileView>> Handle(
        BlockFileAsEvidenceCommand command,
        IFileObjectRepository files,
        IModerationCaseRepository cases,
        IStorageAuditRepository audit,
        ISystemClock clock,
        IUnitOfWork unitOfWork,
        IMessageBus bus,
        CancellationToken ct
    )
    {
        var reason = PlatformReason.Create(command.Reason);
        if (reason.IsFailure)
            return Result.Failure<ModerationFileView>(reason.Error);
        // Antes de tocar el archivo: la transacción guarda lo que ya cambió.
        if (PlatformTicket.Normalize(command.TicketId) is null)
            return Result.Failure<ModerationFileView>(PlatformTicket.Required);
        var file = await files.GetAsync(command.TenantId, command.FileId, ct);
        if (file is null)
            return Result.Failure<ModerationFileView>(FileErrors.NotFound);
        if (EvidenceBlocks.IsPreserved(file))
            return Result.Failure<ModerationFileView>(ContentModerationErrors.FileAlreadyPreserved);

        var operatorAudit = CloudStorageOperatorAudit.Build(
            command.Operator,
            CloudStorageOperatorAudit.ModerationEvidenceBlocked,
            CloudStorageOperatorAudit.FileResource,
            file.Id.ToString(),
            file.TenantId,
            before: new { status = file.Status.ToString() },
            reason: reason.Value.Value
        );
        if (operatorAudit.IsFailure)
            return Result.Failure<ModerationFileView>(operatorAudit.Error);

        var now = clock.UtcNow;
        if (file.BlockAsEvidence(now).IsFailure)
            return Result.Failure<ModerationFileView>(ContentModerationErrors.FileStillProcessing);
        var moderationCase = await ModerationCases.OpenOrGetAsync(
            cases,
            file,
            command.TicketId,
            command.ActorId,
            clock,
            ct
        );
        if (moderationCase.IsFailure)
            return Result.Failure<ModerationFileView>(moderationCase.Error);

        audit.Add(
            PreviewContentReviewFileHandler.Log(
                file,
                command.ActorId,
                EvidenceBlocks.BlockedAction,
                "success",
                command.Audit,
                $"{ModerationCases.Details(moderationCase.Value)}; {reason.Value.Value}",
                now
            )
        );
        await unitOfWork.SaveChangesAsync(ct);
        await CloudStorageOperatorAudit.PublishAsync(bus, operatorAudit.Value);
        return Result.Success(ModerationFileView.From(file, [moderationCase.Value]));
    }
}

/// <summary>PC-20: deshace el bloqueo si fue un error. Con un reporte a NCMEC empezado ya no se puede.</summary>
public sealed record UndoEvidenceBlockCommand(
    Guid TenantId,
    Guid FileId,
    Guid ActorId,
    string? Reason,
    RequestAuditContext Audit,
    PlatformOperatorStamp? Operator = null,
    string? TicketId = null
);

public static class UndoEvidenceBlockHandler
{
    public static async Task<Result<ModerationFileView>> Handle(
        UndoEvidenceBlockCommand command,
        IFileObjectRepository files,
        IModerationCaseRepository cases,
        IStorageAuditRepository audit,
        ISystemClock clock,
        IUnitOfWork unitOfWork,
        IMessageBus bus,
        CancellationToken ct
    )
    {
        var reason = PlatformReason.Create(command.Reason);
        if (reason.IsFailure)
            return Result.Failure<ModerationFileView>(reason.Error);
        if (PlatformTicket.Normalize(command.TicketId) is not { } ticket)
            return Result.Failure<ModerationFileView>(PlatformTicket.Required);
        var file = await files.GetAsync(command.TenantId, command.FileId, ct);
        if (file is null)
            return Result.Failure<ModerationFileView>(FileErrors.NotFound);
        if (EvidenceBlocks.HasNcmecReport(await cases.ListForFilesAsync([file.Id], ct)))
            return Result.Failure<ModerationFileView>(ContentModerationErrors.NcmecReportAlreadyStarted);

        var operatorAudit = CloudStorageOperatorAudit.Build(
            command.Operator,
            CloudStorageOperatorAudit.ModerationEvidenceUnblocked,
            CloudStorageOperatorAudit.FileResource,
            file.Id.ToString(),
            file.TenantId,
            reason: reason.Value.Value
        );
        if (operatorAudit.IsFailure)
            return Result.Failure<ModerationFileView>(operatorAudit.Error);

        var now = clock.UtcNow;
        if (file.UndoEvidenceBlock(now).IsFailure)
            return Result.Failure<ModerationFileView>(ContentModerationErrors.FileNotBlockedHere);
        await ModerationCases.CloseAsync(cases, file, now, ct);

        audit.Add(
            PreviewContentReviewFileHandler.Log(
                file,
                command.ActorId,
                EvidenceBlocks.UnblockedAction,
                "success",
                command.Audit,
                $"ticket:{ticket}; {reason.Value.Value}",
                now
            )
        );
        await unitOfWork.SaveChangesAsync(ct);
        await CloudStorageOperatorAudit.PublishAsync(bus, operatorAudit.Value);
        return Result.Success(ModerationFileView.From(file, []));
    }
}

internal static class EvidenceBlocks
{
    public const string BlockedAction = "moderation.evidence_blocked";
    public const string UnblockedAction = "moderation.evidence_unblocked";

    public static bool IsPreserved(FileObject file) =>
        file.IsLegalHeld && file.LegalHoldOrigin == LegalHoldOrigin.TaxOffix;

    public static bool HasNcmecReport(IEnumerable<ModerationCase> cases) =>
        cases.Any(c => c.State is ModerationCaseState.NcmecReportStarted or ModerationCaseState.NcmecReported);
}

using BuildingBlocks.Messaging.CloudStorageIntegrationEvents;
using BuildingBlocks.Messaging.PlatformIntegrationEvents;
using BuildingBlocks.Persistence;
using BuildingBlocks.Platform.OperatorAudit;
using BuildingBlocks.Results;
using Microsoft.Extensions.Options;
using TaxVision.CloudStorage.Application.Abstractions;
using TaxVision.CloudStorage.Application.Configuration;
using TaxVision.CloudStorage.Application.Files.Commands;
using TaxVision.CloudStorage.Application.Platform;
using TaxVision.CloudStorage.Domain.Audit;
using TaxVision.CloudStorage.Domain.Files;
using TaxVision.CloudStorage.Domain.Moderation;
using TaxVision.CloudStorage.Domain.Quotas;
using Wolverine;

namespace TaxVision.CloudStorage.Application.Moderation;

public sealed record ContentReviewItemView(
    Guid TenantId,
    Guid FileId,
    string Status,
    string OriginalName,
    string? DetectedContentType,
    long SizeBytes,
    string FolderType,
    string OwnerType,
    Guid? OwnerId,
    Guid CreatedBy,
    DateTime CreatedAtUtc,
    DateTime? ScannedAtUtc,
    string? ScanReport,
    bool IsLegalHeld,
    ModerationCaseView? Case = null,
    // PC-20: lo bloqueó un operador como prueba.
    bool BlockedByOperator = false
)
{
    public static ContentReviewItemView From(FileObject file, ModerationCase? moderationCase = null) =>
        new(
            file.TenantId,
            file.Id,
            file.Status.ToString(),
            file.OriginalName,
            file.DetectedContentType,
            file.SizeBytes,
            file.FolderType.ToString(),
            file.OwnerType.ToString(),
            file.OwnerId,
            file.CreatedBy,
            file.CreatedAtUtc,
            file.ScannedAtUtc,
            file.ScanReport,
            file.IsLegalHeld,
            moderationCase is null ? null : ModerationCaseView.From(moderationCase),
            file.EvidenceBlockedAtUtc is not null
        );
}

/// <summary>F1-10 (PC-04, PC-09): el caso abierto del archivo, para la consola.</summary>
public sealed record ModerationCaseView(
    Guid Id,
    string TicketId,
    string State,
    DateTime OpenedAtUtc,
    DateTime? NcmecReportStartedAtUtc,
    string? CyberTiplineReportNumber
)
{
    public static ModerationCaseView From(ModerationCase item) =>
        new(
            item.Id,
            item.TicketId,
            item.State.ToString(),
            item.OpenedAtUtc,
            item.NcmecReportStartedAtUtc,
            item.CyberTiplineReportNumber
        );
}

/// <summary>Cola de PlatformAdmin: PendingReview (por decidir) o BlockedByPolicy (ya bloqueados).</summary>
public sealed record ListContentReviewQueueQuery(FileStatus Status, int Skip, int Take);

public static class ListContentReviewQueueHandler
{
    public static async Task<Result<IReadOnlyList<ContentReviewItemView>>> Handle(
        ListContentReviewQueueQuery query,
        IContentReviewQueue queue,
        IModerationCaseRepository cases,
        CancellationToken ct
    )
    {
        if (query.Status is not (FileStatus.PendingReview or FileStatus.BlockedByPolicy))
            return Result.Failure<IReadOnlyList<ContentReviewItemView>>(ContentModerationErrors.NotUnderModeration);
        var files = await queue.ListAsync(query.Status, Math.Max(0, query.Skip), Math.Clamp(query.Take, 1, 200), ct);
        var latest = await cases.ListForFilesAsync(files.Select(file => file.Id).ToList(), ct);
        return Result.Success<IReadOnlyList<ContentReviewItemView>>(
            files
                .Select(file =>
                    ContentReviewItemView.From(
                        file,
                        latest.FirstOrDefault(c => c.FileId == file.Id && c.TenantId == file.TenantId)
                    )
                )
                .ToList()
        );
    }
}

public sealed record ContentReviewPreviewView(Uri Url, DateTime ExpiresAtUtc, string? ContentType);

/// <summary>URL firmada corta e inline para que el revisor vea el archivo; cada vista queda auditada.</summary>
public sealed record PreviewContentReviewFileCommand(
    Guid TenantId,
    Guid FileId,
    Guid ActorId,
    RequestAuditContext Audit,
    PlatformOperatorStamp? Operator = null,
    string? TicketId = null
);

public static class PreviewContentReviewFileHandler
{
    public static async Task<Result<ContentReviewPreviewView>> Handle(
        PreviewContentReviewFileCommand command,
        IFileObjectRepository files,
        IModerationCaseRepository cases,
        IObjectStorage storage,
        IStorageAuditRepository audit,
        IOptions<CloudStorageOptions> options,
        IStoragePlatformSettingsProvider platform,
        ISystemClock clock,
        IUnitOfWork unitOfWork,
        IMessageBus bus,
        CancellationToken ct
    )
    {
        var file = await files.GetAsync(command.TenantId, command.FileId, ct);
        if (file is null)
            return Result.Failure<ContentReviewPreviewView>(FileErrors.NotFound);
        if (!ModerationCases.UnderModeration(file))
            return Result.Failure<ContentReviewPreviewView>(ContentModerationErrors.NotUnderModeration);

        // V2-F2-L08: ver el archivo de una oficina es una lectura sensible del operador.
        var operatorAudit = CloudStorageOperatorAudit.Build(
            command.Operator,
            CloudStorageOperatorAudit.ModerationPreviewed,
            CloudStorageOperatorAudit.FileResource,
            file.Id.ToString(),
            file.TenantId,
            sensitiveRead: true
        );
        if (operatorAudit.IsFailure)
            return Result.Failure<ContentReviewPreviewView>(operatorAudit.Error);

        // F1-10 (PC-04): la vista previa solo dentro de un caso de moderación con ticket.
        var moderationCase = await ModerationCases.OpenOrGetAsync(
            cases,
            file,
            command.TicketId,
            command.ActorId,
            clock,
            ct
        );
        if (moderationCase.IsFailure)
            return Result.Failure<ContentReviewPreviewView>(moderationCase.Error);

        // Lo del scanner vive en cuarentena; un bloqueo DMCA deja el objeto en el bucket principal.
        var bucket = await storage.ExistsAsync(options.Value.QuarantineBucket, file.ObjectKey, ct)
            ? options.Value.QuarantineBucket
            : options.Value.MainBucket;
        var lifetime = TimeSpan.FromMinutes((await platform.GetAsync(ct)).SignedUrlMinutes);
        var url = await storage.PresignGetAsync(bucket, file.ObjectKey, lifetime, "inline", ct);

        var now = clock.UtcNow;
        audit.Add(
            Log(
                file,
                command.ActorId,
                "moderation.preview",
                "success",
                command.Audit,
                ModerationCases.Details(moderationCase.Value),
                now
            )
        );
        await unitOfWork.SaveChangesAsync(ct);
        await CloudStorageOperatorAudit.PublishAsync(bus, operatorAudit.Value);
        // DV2-16: la oficina dueña recibe un aviso por cada vista previa, sin deduplicar.
        // F1-10 (PC-07): si el material ya se reportó, no se avisa (no alertar a quien lo subió).
        if (file.IsLegalHeld && file.LegalHoldOrigin == LegalHoldOrigin.TaxOffix)
            return Result.Success(new ContentReviewPreviewView(url, now + lifetime, file.DetectedContentType));
        await bus.PublishAsync(
            new ModerationPreviewAccessedIntegrationEvent
            {
                TenantId = file.TenantId,
                FileId = file.Id,
                CorrelationId = command.Audit.CorrelationId,
            }
        );
        return Result.Success(new ContentReviewPreviewView(url, now + lifetime, file.DetectedContentType));
    }

    internal static StorageAccessLog Log(
        FileObject file,
        Guid actorId,
        string action,
        string outcome,
        RequestAuditContext context,
        string? details,
        DateTime nowUtc
    ) =>
        StorageAccessLog.Create(
            file.TenantId,
            file.Id,
            actorId,
            action,
            outcome,
            context.IpAddress,
            context.UserAgent,
            context.CorrelationId,
            details,
            nowUtc
        );
}

/// <summary>
/// El revisor confirma que el contenido es apto: vuelve de cuarentena al bucket principal, cuenta en la
/// cuota y se publica como cualquier archivo limpio. Idempotente ante un reintento tras mover el objeto.
/// </summary>
public sealed record ApproveContentReviewCommand(
    Guid TenantId,
    Guid FileId,
    Guid ActorId,
    RequestAuditContext Audit,
    PlatformOperatorStamp? Operator = null
);

public static class ApproveContentReviewHandler
{
    public static async Task<Result> Handle(
        ApproveContentReviewCommand command,
        IFileObjectRepository files,
        IModerationCaseRepository cases,
        IStorageLimitRepository limits,
        IObjectStorage storage,
        IStorageAuditRepository audit,
        IOptions<CloudStorageOptions> options,
        ISystemClock clock,
        IUnitOfWork unitOfWork,
        IMessageBus bus,
        CancellationToken ct
    )
    {
        var file = await files.GetAsync(command.TenantId, command.FileId, ct);
        if (file is null)
            return Result.Failure(FileErrors.NotFound);
        if (file.Status != FileStatus.PendingReview)
            return Result.Failure(ContentModerationErrors.NotUnderModeration);

        var operatorAudit = ReviewAudit.Build(command.Operator, CloudStorageOperatorAudit.ModerationApproved, file);
        if (operatorAudit.IsFailure)
            return Result.Failure(operatorAudit.Error);

        var limit = await limits.GetAsync(command.TenantId, ct);
        if (limit is null)
            return Result.Failure(QuotaErrors.NotProvisioned);
        var reserved = limit.Reserve(file.SizeBytes);
        if (reserved.IsFailure)
            return reserved;

        var now = clock.UtcNow;
        var approved = file.ApproveReview(now, command.Audit.CorrelationId);
        if (approved.IsFailure)
            return approved;
        await ModerationCases.CloseAsync(cases, file, now, ct);

        // El objeto puede seguir en temp si RelocateScannedBlob todavía no lo movió a cuarentena.
        var main = options.Value.MainBucket;
        var source = await ScanFileHandler.LocateStoredObjectAsync(storage, options.Value, file.ObjectKey, ct);
        if (source is not null && source != main)
            await storage.CopyAsync(source, file.ObjectKey, main, ct);
        foreach (var bucket in new[] { options.Value.TempBucket, options.Value.QuarantineBucket })
        {
            if (await storage.ExistsAsync(bucket, file.ObjectKey, ct))
                await storage.DeleteAsync(bucket, file.ObjectKey, ct);
        }
        if (file.FolderType == FolderType.Avatars)
            await storage.SetObjectTagsAsync(main, file.ObjectKey, StorageObjectTags.Avatar, ct);

        limit.Commit(file.SizeBytes);
        audit.Add(
            PreviewContentReviewFileHandler.Log(
                file,
                command.ActorId,
                "moderation.review",
                "approved",
                command.Audit,
                null,
                now
            )
        );
        await unitOfWork.SaveChangesAsync(ct);
        await CloudStorageOperatorAudit.PublishAsync(bus, operatorAudit.Value);
        return Result.Success();
    }
}

/// <summary>El revisor confirma la violación: queda bloqueado en cuarentena y retenido como evidencia.</summary>
public sealed record RejectContentReviewCommand(
    Guid TenantId,
    Guid FileId,
    Guid ActorId,
    string? Notes,
    RequestAuditContext Audit,
    PlatformOperatorStamp? Operator = null
);

public static class RejectContentReviewHandler
{
    public const int NotesMaxLength = 2000;
    private const string Report = "Blocked after content review.";

    public static async Task<Result> Handle(
        RejectContentReviewCommand command,
        IFileObjectRepository files,
        IModerationCaseRepository cases,
        IStorageAuditRepository audit,
        ISystemClock clock,
        IUnitOfWork unitOfWork,
        IMessageBus bus,
        CancellationToken ct
    )
    {
        if (string.IsNullOrWhiteSpace(command.Notes))
            return Result.Failure(ContentModerationErrors.ReasonRequired);
        var file = await files.GetAsync(command.TenantId, command.FileId, ct);
        if (file is null)
            return Result.Failure(FileErrors.NotFound);
        if (file.Status != FileStatus.PendingReview)
            return Result.Failure(ContentModerationErrors.NotUnderModeration);

        // Las notas del revisor no viajan: quedan en StorageAccessLogs.
        var operatorAudit = ReviewAudit.Build(command.Operator, CloudStorageOperatorAudit.ModerationRejected, file);
        if (operatorAudit.IsFailure)
            return Result.Failure(operatorAudit.Error);

        var now = clock.UtcNow;
        var rejected = file.RejectReview(Report, now, command.Audit.CorrelationId);
        if (rejected.IsFailure)
            return rejected;
        // PC-09: si la oficina ya lo retenía, quedan las dos retenciones.
        file.HoldAsEvidence();
        await ModerationCases.CloseAsync(cases, file, now, ct);

        audit.Add(
            PreviewContentReviewFileHandler.Log(
                file,
                command.ActorId,
                "moderation.review",
                "rejected",
                command.Audit,
                Trim(command.Notes),
                now
            )
        );
        await unitOfWork.SaveChangesAsync(ct);
        await CloudStorageOperatorAudit.PublishAsync(bus, operatorAudit.Value);
        return Result.Success();
    }

    internal static string? Trim(string? notes) =>
        string.IsNullOrWhiteSpace(notes) ? null
        : notes.Length > NotesMaxLength ? notes[..NotesMaxLength]
        : notes.Trim();
}

/// <summary>
/// "Reportar": deja constancia de que el material se reportó (p. ej. a NCMEC; la denuncia la hace una
/// persona, no el sistema) y lo retiene con legal hold para que nada lo purgue. Idempotente.
/// </summary>
public sealed record ReportContentReviewFileCommand(
    Guid TenantId,
    Guid FileId,
    Guid ActorId,
    string? Notes,
    RequestAuditContext Audit,
    PlatformOperatorStamp? Operator = null,
    string? TicketId = null
);

/// <summary>F1-10 (PC-09): el caso y el enlace del CyberTipline para seguir el procedimiento manual.</summary>
public sealed record ReportContentReviewFileResponse(bool LegalHoldPlaced, Guid CaseId, Uri CyberTiplineUrl);

public static class ReportContentReviewFileHandler
{
    public static async Task<Result<ReportContentReviewFileResponse>> Handle(
        ReportContentReviewFileCommand command,
        IFileObjectRepository files,
        IModerationCaseRepository cases,
        IStorageAuditRepository audit,
        ISystemClock clock,
        IUnitOfWork unitOfWork,
        IMessageBus bus,
        CancellationToken ct
    )
    {
        if (string.IsNullOrWhiteSpace(command.Notes))
            return Result.Failure<ReportContentReviewFileResponse>(ContentModerationErrors.ReasonRequired);
        var file = await files.GetAsync(command.TenantId, command.FileId, ct);
        if (file is null)
            return Result.Failure<ReportContentReviewFileResponse>(FileErrors.NotFound);
        if (!ModerationCases.UnderModeration(file))
            return Result.Failure<ReportContentReviewFileResponse>(ContentModerationErrors.NotUnderModeration);

        var placed = !(file.IsLegalHeld && file.LegalHoldOrigin == LegalHoldOrigin.TaxOffix);
        var operatorAudit = ReviewAudit.Build(
            command.Operator,
            CloudStorageOperatorAudit.ModerationReported,
            file,
            new { legalHoldPlaced = placed }
        );
        if (operatorAudit.IsFailure)
            return Result.Failure<ReportContentReviewFileResponse>(operatorAudit.Error);
        // F1-10 (PC-09, D-43): el reporte a NCMEC es manual; aquí se abre el caso y se preserva la evidencia.
        var moderationCase = await ModerationCases.OpenOrGetAsync(
            cases,
            file,
            command.TicketId,
            command.ActorId,
            clock,
            ct
        );
        if (moderationCase.IsFailure)
            return Result.Failure<ReportContentReviewFileResponse>(moderationCase.Error);
        var started = moderationCase.Value.StartNcmecReport(clock.UtcNow);
        if (started.IsFailure)
            return Result.Failure<ReportContentReviewFileResponse>(started.Error);
        file.HoldAsEvidence();
        audit.Add(
            PreviewContentReviewFileHandler.Log(
                file,
                command.ActorId,
                "moderation.reported",
                "success",
                command.Audit,
                RejectContentReviewHandler.Trim(
                    $"{ModerationCases.Details(moderationCase.Value)}; {command.Notes!.Trim()}"
                ),
                clock.UtcNow
            )
        );
        await unitOfWork.SaveChangesAsync(ct);
        await CloudStorageOperatorAudit.PublishAsync(bus, operatorAudit.Value);
        return Result.Success(
            new ReportContentReviewFileResponse(placed, moderationCase.Value.Id, NcmecProcedure.CyberTiplineUrl)
        );
    }
}

/// <summary>F1-10 (PC-09): el operador carga el número que le dio el CyberTipline; cierra el caso.</summary>
public sealed record RecordCyberTiplineReportCommand(
    Guid TenantId,
    Guid FileId,
    Guid ActorId,
    string? ReportNumber,
    RequestAuditContext Audit,
    PlatformOperatorStamp? Operator = null
);

public static class RecordCyberTiplineReportHandler
{
    public static async Task<Result> Handle(
        RecordCyberTiplineReportCommand command,
        IModerationCaseRepository cases,
        IStorageAuditRepository audit,
        ISystemClock clock,
        IUnitOfWork unitOfWork,
        IMessageBus bus,
        CancellationToken ct
    )
    {
        var moderationCase = await cases.GetOpenAsync(command.TenantId, command.FileId, ct);
        if (moderationCase is null)
            return Result.Failure(ContentModerationErrors.NcmecReportNotStarted);

        var operatorAudit = CloudStorageOperatorAudit.Build(
            command.Operator,
            CloudStorageOperatorAudit.ModerationNcmecReported,
            CloudStorageOperatorAudit.FileResource,
            command.FileId.ToString(),
            command.TenantId
        );
        if (operatorAudit.IsFailure)
            return Result.Failure(operatorAudit.Error);

        var now = clock.UtcNow;
        var recorded = moderationCase.RecordCyberTiplineReport(command.ReportNumber, now);
        if (recorded.IsFailure)
            return recorded;

        audit.Add(
            StorageAccessLog.Create(
                command.TenantId,
                command.FileId,
                command.ActorId,
                "moderation.ncmec_reported",
                "success",
                command.Audit.IpAddress,
                command.Audit.UserAgent,
                command.Audit.CorrelationId,
                $"{ModerationCases.Details(moderationCase)}; cybertipline:{moderationCase.CyberTiplineReportNumber}",
                now
            )
        );
        await unitOfWork.SaveChangesAsync(ct);
        await CloudStorageOperatorAudit.PublishAsync(bus, operatorAudit.Value);
        return Result.Success();
    }
}

/// <summary>F1-10 (PC-04, PC-09): abre el caso del archivo con el ticket, o usa el que ya está abierto.</summary>
internal static class ModerationCases
{
    public static async Task<Result<ModerationCase>> OpenOrGetAsync(
        IModerationCaseRepository cases,
        FileObject file,
        string? ticketId,
        Guid actorId,
        ISystemClock clock,
        CancellationToken ct
    )
    {
        // Cada acción trae su ticket, aunque el caso ya exista.
        if (PlatformTicket.Normalize(ticketId) is null)
            return Result.Failure<ModerationCase>(PlatformTicket.Required);
        if (await cases.GetOpenAsync(file.TenantId, file.Id, ct) is { } open)
            return Result.Success(open);
        var opened = ModerationCase.Open(file.TenantId, file.Id, ticketId, actorId, clock.UtcNow);
        if (opened.IsSuccess)
            cases.Add(opened.Value);
        return opened;
    }

    /// <summary>El archivo está en revisión o bloqueado, aunque la oficina lo haya mandado a la papelera.</summary>
    public static bool UnderModeration(FileObject file) =>
        file.EffectiveStatus is FileStatus.PendingReview or FileStatus.BlockedByPolicy;

    /// <summary>PC-09: un caso abierto no vence; se cierra al decidir. El que ya empezó el reporte sigue abierto.</summary>
    public static async Task CloseAsync(
        IModerationCaseRepository cases,
        FileObject file,
        DateTime nowUtc,
        CancellationToken ct
    )
    {
        if (await cases.GetOpenAsync(file.TenantId, file.Id, ct) is { } open)
            open.CloseWithoutReport(nowUtc);
    }

    public static string Details(ModerationCase moderationCase) =>
        $"case:{moderationCase.Id}; ticket:{moderationCase.TicketId}";
}

/// <summary>Registro del operador para una decisión de revisión: solo ids y la oficina dueña.</summary>
internal static class ReviewAudit
{
    public static Result<PlatformOperatorActionRecordedIntegrationEvent?> Build(
        PlatformOperatorStamp? stamp,
        string action,
        FileObject file,
        object? after = null
    ) =>
        CloudStorageOperatorAudit.Build(
            stamp,
            action,
            CloudStorageOperatorAudit.FileResource,
            file.Id.ToString(),
            file.TenantId,
            after: after
        );
}

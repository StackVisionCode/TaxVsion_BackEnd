using BuildingBlocks.Messaging.CloudStorageIntegrationEvents;
using BuildingBlocks.Messaging.PlatformIntegrationEvents;
using BuildingBlocks.Persistence;
using BuildingBlocks.Platform.OperatorAudit;
using BuildingBlocks.Results;
using TaxVision.CloudStorage.Application.Abstractions;
using TaxVision.CloudStorage.Application.Platform;
using TaxVision.CloudStorage.Domain.Audit;
using TaxVision.CloudStorage.Domain.Files;
using TaxVision.CloudStorage.Domain.Legal;
using Wolverine;

namespace TaxVision.CloudStorage.Application.Legal;

/// <summary>
/// Fase L1.3 — registra un takedown DMCA: crea el expediente, bloquea el archivo
/// (BlockForTakedown) y lo pone bajo legal hold para que no pueda purgarse
/// mientras el reclamo sigue abierto. Platform-only (cloudstorage.legal.manage),
/// mismo criterio que SetLegalHoldCommand: no valida StorageActorScope.
/// </summary>
public sealed record RegisterDmcaTakedownCommand(
    Guid TenantId,
    Guid ActorId,
    Guid FileId,
    string ClaimantName,
    string ClaimantEmail,
    string CopyrightedWorkDescription,
    string InfringingMaterialDescription,
    bool SwornStatementAccepted,
    RequestAuditContext Audit,
    string? Reason = null,
    PlatformOperatorStamp? Operator = null
);

public static class RegisterDmcaTakedownHandler
{
    public static async Task<Result<Guid>> Handle(
        RegisterDmcaTakedownCommand command,
        IFileObjectRepository files,
        IDmcaNoticeRepository notices,
        IStorageAuditRepository audit,
        ISystemClock clock,
        IUnitOfWork unitOfWork,
        IMessageBus bus,
        CancellationToken ct
    )
    {
        // Escritura de plataforma: motivo de 10 a 500 caracteres.
        var reason = PlatformReason.Create(command.Reason);
        if (reason.IsFailure)
            return Result.Failure<Guid>(reason.Error);

        var file = await files.GetAsync(command.TenantId, command.FileId, ct);
        if (file is null)
            return Result.Failure<Guid>(FileErrors.NotFound);

        if (await notices.HasActiveNoticeForFileAsync(command.TenantId, command.FileId, ct))
            return Result.Failure<Guid>(DmcaErrors.ActiveNoticeAlreadyExists);

        var claimantEmail = ClaimantEmail.Create(command.ClaimantEmail);
        if (claimantEmail.IsFailure)
            return Result.Failure<Guid>(claimantEmail.Error);

        // V2-F2-L08: el registro del operador se arma antes de bloquear; sin datos del reclamante.
        var noticeId = Guid.NewGuid();
        var operatorAudit = CloudStorageOperatorAudit.Build(
            command.Operator,
            CloudStorageOperatorAudit.DmcaTakedownRegistered,
            CloudStorageOperatorAudit.DmcaNoticeResource,
            noticeId.ToString(),
            command.TenantId,
            after: new { fileId = file.Id, legalHold = true },
            reason: reason.Value.Value
        );
        if (operatorAudit.IsFailure)
            return Result.Failure<Guid>(operatorAudit.Error);

        var now = clock.UtcNow;
        var registered = DmcaNotice.Register(
            noticeId,
            command.TenantId,
            command.FileId,
            command.ClaimantName,
            claimantEmail.Value,
            command.CopyrightedWorkDescription,
            command.InfringingMaterialDescription,
            command.SwornStatementAccepted,
            command.ActorId,
            now
        );
        if (registered.IsFailure)
            return Result.Failure<Guid>(registered.Error);

        var blocked = file.BlockForTakedown(now);
        if (blocked.IsFailure)
            return Result.Failure<Guid>(blocked.Error);

        if (!file.IsLegalHeld)
            file.PlaceLegalHold(LegalHoldOrigin.Dmca);

        var notice = registered.Value;
        notices.Add(notice);
        audit.Add(
            StorageAccessLog.Create(
                command.TenantId,
                file.Id,
                command.ActorId,
                "dmca.takedown.registered",
                "success",
                command.Audit.IpAddress,
                command.Audit.UserAgent,
                command.Audit.CorrelationId,
                $"noticeId={notice.Id};claimant={command.ClaimantName}",
                now
            )
        );
        await unitOfWork.SaveChangesAsync(ct);
        await bus.PublishAsync(
            new FileBlockedByDmcaTakedownIntegrationEvent
            {
                TenantId = command.TenantId,
                FileId = file.Id,
                DmcaNoticeId = notice.Id,
                CreatedBy = file.CreatedBy,
                CorrelationId = command.Audit.CorrelationId,
            }
        );
        // V2-F8-L10: aviso a la oficina dueña; sin nombre de archivo, solo id y categoría.
        await bus.PublishAsync(
            new DmcaNoticeRecordedIntegrationEvent
            {
                TenantId = command.TenantId,
                NoticeId = notice.Id,
                FileId = file.Id,
                Category = StorageCategories.ForFileName(file.OriginalName),
                RecordedAtUtc = now,
                CorrelationId = command.Audit.CorrelationId,
            }
        );
        await CloudStorageOperatorAudit.PublishAsync(bus, operatorAudit.Value);
        return Result.Success(notice.Id);
    }
}

/// <summary>Fase L1.3 — el uploader/tenant disputa un takedown recibido. Tenant-side (cloudstorage.file.dmca_counternotice), a diferencia del registro/reinstalacion.</summary>
public sealed record SubmitDmcaCounterNoticeCommand(
    Guid TenantId,
    Guid ActorId,
    Guid DmcaNoticeId,
    string CounterNoticeText,
    StorageActorScope Scope,
    RequestAuditContext Audit,
    PlatformOperatorStamp? Operator = null
);

public static class SubmitDmcaCounterNoticeHandler
{
    public static async Task<Result> Handle(
        SubmitDmcaCounterNoticeCommand command,
        IDmcaNoticeRepository notices,
        IFileObjectRepository files,
        IStorageAuditRepository audit,
        ISystemClock clock,
        IUnitOfWork unitOfWork,
        IMessageBus bus,
        CancellationToken ct
    )
    {
        var notice = await notices.GetAsync(command.TenantId, command.DmcaNoticeId, ct);
        if (notice is null)
            return Result.Failure(DmcaErrors.NotFound);

        var file = await files.GetAsync(command.TenantId, notice.FileId, ct);
        if (file is null || !command.Scope.CanAccess(file))
            return Result.Failure(FileErrors.NotFound);

        // El texto de la contranotificación no viaja: queda en el expediente.
        var operatorAudit = CloudStorageOperatorAudit.Build(
            command.Operator,
            CloudStorageOperatorAudit.DmcaCounterNoticeSubmitted,
            CloudStorageOperatorAudit.DmcaNoticeResource,
            notice.Id.ToString(),
            command.TenantId,
            after: new { fileId = file.Id }
        );
        if (operatorAudit.IsFailure)
            return Result.Failure(operatorAudit.Error);

        var now = clock.UtcNow;
        var submitted = notice.SubmitCounterNotice(command.CounterNoticeText, command.ActorId, now);
        if (submitted.IsFailure)
            return submitted;

        audit.Add(
            StorageAccessLog.Create(
                command.TenantId,
                notice.FileId,
                command.ActorId,
                "dmca.counter_notice.submitted",
                "success",
                command.Audit.IpAddress,
                command.Audit.UserAgent,
                command.Audit.CorrelationId,
                $"noticeId={notice.Id}",
                now
            )
        );
        await unitOfWork.SaveChangesAsync(ct);
        await bus.PublishAsync(
            new DmcaCounterNoticeSubmittedIntegrationEvent
            {
                TenantId = command.TenantId,
                FileId = file.Id,
                DmcaNoticeId = notice.Id,
                CreatedBy = file.CreatedBy,
                CorrelationId = command.Audit.CorrelationId,
            }
        );
        await CloudStorageOperatorAudit.PublishAsync(bus, operatorAudit.Value);
        return Result.Success();
    }
}

/// <summary>Fase L1.3 — el equipo legal cierra el expediente reinstalando el archivo. Solo plataforma, con motivo.</summary>
public sealed record ReinstateDmcaFileCommand(
    Guid TenantId,
    Guid ActorId,
    Guid DmcaNoticeId,
    string? ResolutionNotes,
    RequestAuditContext Audit,
    string? Reason = null,
    PlatformOperatorStamp? Operator = null
);

public static class ReinstateDmcaFileHandler
{
    public static async Task<Result> Handle(
        ReinstateDmcaFileCommand command,
        IDmcaNoticeRepository notices,
        IFileObjectRepository files,
        IStorageAuditRepository audit,
        ISystemClock clock,
        IUnitOfWork unitOfWork,
        IMessageBus bus,
        CancellationToken ct
    )
    {
        var reason = PlatformReason.Create(command.Reason);
        if (reason.IsFailure)
            return Result.Failure(reason.Error);

        var notice = await notices.GetAsync(command.TenantId, command.DmcaNoticeId, ct);
        if (notice is null)
            return Result.Failure(DmcaErrors.NotFound);

        // PC-20: con el archivo guardado como prueba el expediente no se cierra reinstalándolo.
        var file = await files.GetAsync(command.TenantId, notice.FileId, ct);
        if (file is null)
            return Result.Failure(FileErrors.NotFound);
        if (file.IsLegalHeld && file.LegalHoldOrigin == LegalHoldOrigin.TaxOffix)
            return Result.Failure(FileErrors.ReportedFileCannotBeApproved);

        // Las notas de resolución no viajan: quedan en el expediente.
        var operatorAudit = CloudStorageOperatorAudit.Build(
            command.Operator,
            CloudStorageOperatorAudit.DmcaFileReinstated,
            CloudStorageOperatorAudit.DmcaNoticeResource,
            notice.Id.ToString(),
            command.TenantId,
            after: new { fileId = notice.FileId },
            reason: reason.Value.Value
        );
        if (operatorAudit.IsFailure)
            return Result.Failure(operatorAudit.Error);

        var now = clock.UtcNow;
        // Sin notas, el expediente guarda el motivo.
        var reinstatedNotice = notice.Reinstate(command.ActorId, command.ResolutionNotes ?? reason.Value.Value, now);
        if (reinstatedNotice.IsFailure)
            return reinstatedNotice;

        var reinstatedFile = file.ReinstateFromTakedown(now);
        if (reinstatedFile.IsFailure)
            return reinstatedFile;

        // PC-05: reinstalar quita solo el hold que puso el DMCA, no el de la oficina ni el de TaxOffix.
        if (file.IsLegalHeld && file.LegalHoldOrigin == LegalHoldOrigin.Dmca)
            file.LiftLegalHold(LegalHoldOrigin.Dmca);

        audit.Add(
            StorageAccessLog.Create(
                command.TenantId,
                file.Id,
                command.ActorId,
                "dmca.file.reinstated",
                "success",
                command.Audit.IpAddress,
                command.Audit.UserAgent,
                command.Audit.CorrelationId,
                $"noticeId={notice.Id}",
                now
            )
        );
        await unitOfWork.SaveChangesAsync(ct);
        await bus.PublishAsync(
            new FileReinstatedFromTakedownIntegrationEvent
            {
                TenantId = command.TenantId,
                FileId = file.Id,
                DmcaNoticeId = notice.Id,
                CreatedBy = file.CreatedBy,
                CorrelationId = command.Audit.CorrelationId,
            }
        );
        await CloudStorageOperatorAudit.PublishAsync(bus, operatorAudit.Value);
        return Result.Success();
    }
}

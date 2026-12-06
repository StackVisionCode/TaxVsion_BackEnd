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
using Wolverine;

namespace TaxVision.CloudStorage.Application.Administration;

public enum ProblemFileKind
{
    Infected,
    ScanFailed,
    StuckScan,
    StagingOrphan,
}

/// <summary>Archivo con problemas: solo id, estado, tamaño y fechas. Nunca el nombre, la clave ni el dueño.</summary>
public sealed record ProblemFileItem(
    Guid FileId,
    Guid TenantId,
    string Kind,
    string Status,
    long SizeBytes,
    DateTime CreatedAtUtc,
    DateTime? SinceUtc,
    int ScanAttemptCount
);

public sealed record ProblemFilesSummary(
    int Infected,
    long InfectedBytes,
    int ScanFailed,
    long ScanFailedBytes,
    int StuckScans,
    long StuckScanBytes,
    int StagingOrphans,
    long StagingOrphanBytes,
    DateTime GeneratedAtUtc
);

public sealed record ProblemFilesResponse(
    ProblemFilesSummary Summary,
    string? Kind,
    IReadOnlyList<ProblemFileItem> Items
);

public sealed record ProblemFileCounts(
    int Infected,
    long InfectedBytes,
    int ScanFailed,
    long ScanFailedBytes,
    int StuckScans,
    long StuckScanBytes
);

/// <summary>Objeto de la zona temporal sin archivo registrado. La clave no sale de CloudStorage.</summary>
public sealed record StagingOrphan(
    Guid TenantId,
    Guid FileId,
    string ObjectKey,
    long SizeBytes,
    DateTime LastModifiedUtc
);

/// <summary>Lectura cross-tenant de archivos con problemas (consulta de plataforma).</summary>
public interface IProblemFilesReader
{
    Task<ProblemFileCounts> CountAsync(Guid? tenantId, DateTime stuckBeforeUtc, CancellationToken ct);

    Task<IReadOnlyList<ProblemFileItem>> ListAsync(
        ProblemFileKind kind,
        Guid? tenantId,
        DateTime stuckBeforeUtc,
        int take,
        CancellationToken ct
    );
}

/// <summary>Busca en la zona temporal de servicio objetos viejos sin archivo registrado.</summary>
public interface IStagingOrphanScanner
{
    Task<IReadOnlyList<StagingOrphan>> ListAsync(DateTime olderThanUtc, int max, CancellationToken ct);
}

public static class ProblemFileErrors
{
    public static readonly Error InvalidKind = new(
        "File.ProblemKindInvalid",
        "Kind must be Infected, ScanFailed, StuckScan or StagingOrphan."
    );

    public static readonly Error QuarantinedNoAction = new(
        "File.Quarantined",
        "Infected files stay in quarantine; no action is available."
    );
}

/// <summary>Sin <c>Kind</c> solo vuelve el resumen. Sin <c>TenantId</c>, todas las oficinas.</summary>
public sealed record ListProblemFilesQuery(string? Kind = null, Guid? TenantId = null, int Take = 100)
{
    public const int MaxTake = 500;
}

public static class ListProblemFilesHandler
{
    public static async Task<Result<ProblemFilesResponse>> Handle(
        ListProblemFilesQuery query,
        IProblemFilesReader reader,
        IStagingOrphanScanner staging,
        IOptions<CloudStorageOptions> options,
        ISystemClock clock,
        CancellationToken ct
    )
    {
        ProblemFileKind? kind = null;
        if (!string.IsNullOrWhiteSpace(query.Kind))
        {
            if (
                !Enum.TryParse<ProblemFileKind>(query.Kind, ignoreCase: true, out var parsed) || !Enum.IsDefined(parsed)
            )
                return Result.Failure<ProblemFilesResponse>(ProblemFileErrors.InvalidKind);
            kind = parsed;
        }

        var config = options.Value;
        var now = clock.UtcNow;
        var stuckBefore = now.AddMinutes(-config.StuckScanThresholdMinutes);
        var take = Math.Clamp(query.Take, 1, ListProblemFilesQuery.MaxTake);

        var counts = await reader.CountAsync(query.TenantId, stuckBefore, ct);
        var orphans = (
            await staging.ListAsync(now.AddHours(-config.StagingOrphanGraceHours), config.StagingOrphanScanLimit, ct)
        )
            .Where(orphan => query.TenantId is null || orphan.TenantId == query.TenantId)
            .ToList();

        var summary = new ProblemFilesSummary(
            counts.Infected,
            counts.InfectedBytes,
            counts.ScanFailed,
            counts.ScanFailedBytes,
            counts.StuckScans,
            counts.StuckScanBytes,
            orphans.Count,
            orphans.Sum(orphan => orphan.SizeBytes),
            now
        );

        IReadOnlyList<ProblemFileItem> items = kind switch
        {
            null => [],
            ProblemFileKind.StagingOrphan => orphans
                .OrderBy(orphan => orphan.LastModifiedUtc)
                .Take(take)
                .Select(orphan => new ProblemFileItem(
                    orphan.FileId,
                    orphan.TenantId,
                    nameof(ProblemFileKind.StagingOrphan),
                    "Staged",
                    orphan.SizeBytes,
                    orphan.LastModifiedUtc,
                    orphan.LastModifiedUtc,
                    0
                ))
                .ToList(),
            _ => await reader.ListAsync(kind.Value, query.TenantId, stuckBefore, take, ct),
        };

        return Result.Success(new ProblemFilesResponse(summary, kind?.ToString(), items));
    }
}

/// <summary>
/// Reescaneo de plataforma con motivo: un ScanFailed (reserva cuota de nuevo, CST-2) o uno atascado en
/// PendingScan/Scanning. Los infectados siguen en cuarentena sin acción.
/// </summary>
public sealed record RescanProblemFileCommand(
    Guid TenantId,
    Guid FileId,
    Guid ActorId,
    string? Reason,
    PlatformOperatorStamp? Operator = null
);

public static class RescanProblemFileHandler
{
    public static async Task<Result> Handle(
        RescanProblemFileCommand command,
        IFileObjectRepository files,
        IStorageLimitRepository limits,
        IStorageAuditRepository audit,
        IObjectStorage storage,
        IOptions<CloudStorageOptions> options,
        ISystemClock clock,
        IUnitOfWork unitOfWork,
        IMessageBus bus,
        CancellationToken ct
    )
    {
        var reason = PlatformReason.Create(command.Reason);
        if (reason.IsFailure)
            return Result.Failure(reason.Error);

        var file = await files.GetAsync(command.TenantId, command.FileId, ct);
        if (file is null)
            return Result.Failure(FileErrors.NotFound);
        if (file.Status == FileStatus.Infected)
            return Result.Failure(ProblemFileErrors.QuarantinedNoAction);

        // El registro del operador se arma antes de tocar el archivo.
        var operatorAudit = CloudStorageOperatorAudit.Build(
            command.Operator,
            CloudStorageOperatorAudit.FileRescanRequested,
            CloudStorageOperatorAudit.FileResource,
            file.Id.ToString(),
            file.TenantId,
            before: new { status = file.Status.ToString() },
            reason: reason.Value.Value
        );
        if (operatorAudit.IsFailure)
            return Result.Failure(operatorAudit.Error);

        var result =
            file.Status == FileStatus.ScanFailed
                ? await RescanFileHandler.Handle(
                    new RescanFileCommand(command.TenantId, command.FileId, command.ActorId),
                    files,
                    limits,
                    audit,
                    storage,
                    options,
                    clock,
                    unitOfWork,
                    bus,
                    ct
                )
                : await RescanStuckAsync(
                    file,
                    command.ActorId,
                    audit,
                    storage,
                    options.Value,
                    clock,
                    unitOfWork,
                    bus,
                    ct
                );

        if (result.IsSuccess)
            await CloudStorageOperatorAudit.PublishAsync(bus, operatorAudit.Value);
        return result;
    }

    private static async Task<Result> RescanStuckAsync(
        FileObject file,
        Guid actorId,
        IStorageAuditRepository audit,
        IObjectStorage storage,
        CloudStorageOptions config,
        ISystemClock clock,
        IUnitOfWork unitOfWork,
        IMessageBus bus,
        CancellationToken ct
    )
    {
        if (file.Status is not (FileStatus.PendingScan or FileStatus.Scanning))
            return Result.Failure(FileErrors.InvalidTransition);
        if (await ScanFileHandler.LocateStoredObjectAsync(storage, config, file.ObjectKey, ct) is null)
            return Result.Failure(FileErrors.BlobMissing);
        var now = clock.UtcNow;
        var rescan = file.RequestStuckRescan(now, now.AddMinutes(-config.StuckScanThresholdMinutes));
        if (rescan.IsFailure)
            return rescan;

        var correlationId = $"rescan-{file.Id:N}";
        audit.Add(
            StorageAccessLog.Create(
                file.TenantId,
                file.Id,
                actorId,
                "scan.rescan",
                "pending-scan",
                null,
                null,
                correlationId,
                "stuck",
                now
            )
        );
        await unitOfWork.SaveChangesAsync(ct);
        await bus.PublishAsync(new ScanFileCommand(file.TenantId, file.Id, correlationId));
        return Result.Success();
    }
}

/// <summary>Resultado del borrado de temporales huérfanos: solo conteos.</summary>
public sealed record StagingOrphansPurgeReport(int Deleted, long DeletedBytes, int Skipped);

/// <summary>
/// Borra objetos huérfanos de la zona temporal de servicio (no son datos de negocio: nunca tuvieron archivo). Se
/// vuelve a comprobar cada uno; sin <c>FileIds</c>, todos los que hoy cumplen la regla.
/// </summary>
public sealed record PurgeStagingOrphansCommand(
    string? Reason,
    IReadOnlyList<Guid>? FileIds,
    PlatformOperatorStamp? Operator = null
);

public static class PurgeStagingOrphansHandler
{
    public static async Task<Result<StagingOrphansPurgeReport>> Handle(
        PurgeStagingOrphansCommand command,
        IStagingOrphanScanner staging,
        IObjectStorage storage,
        IOptions<CloudStorageOptions> options,
        ISystemClock clock,
        IMessageBus bus,
        CancellationToken ct
    )
    {
        var reason = PlatformReason.Create(command.Reason);
        if (reason.IsFailure)
            return Result.Failure<StagingOrphansPurgeReport>(reason.Error);

        var config = options.Value;
        var orphans = await staging.ListAsync(
            clock.UtcNow.AddHours(-config.StagingOrphanGraceHours),
            config.StagingOrphanScanLimit,
            ct
        );
        var requested = command.FileIds?.ToHashSet();
        var targets = requested is null ? orphans : orphans.Where(o => requested.Contains(o.FileId)).ToList();
        var skipped = requested is null ? 0 : requested.Count - targets.Count;

        var operatorAudit = CloudStorageOperatorAudit.Build(
            command.Operator,
            CloudStorageOperatorAudit.StagingOrphansPurged,
            CloudStorageOperatorAudit.StagingZoneResource,
            "service-staging",
            after: new
            {
                deleted = targets.Count,
                deletedBytes = targets.Sum(o => o.SizeBytes),
                skipped,
            },
            reason: reason.Value.Value
        );
        if (operatorAudit.IsFailure)
            return Result.Failure<StagingOrphansPurgeReport>(operatorAudit.Error);

        foreach (var orphan in targets)
            await storage.DeleteAsync(config.TempBucket, orphan.ObjectKey, ct);

        await CloudStorageOperatorAudit.PublishAsync(bus, operatorAudit.Value);
        return Result.Success(new StagingOrphansPurgeReport(targets.Count, targets.Sum(o => o.SizeBytes), skipped));
    }
}

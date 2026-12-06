using BuildingBlocks.Domain;
using BuildingBlocks.Platform.OperatorAudit;
using BuildingBlocks.Results;
using BuildingBlocks.Tenancy;
using TaxVision.Tenant.Domain.Enums;

namespace TaxVision.Tenant.Domain;

/// <summary>Paso del calendario de retención que tocó en una pasada del job.</summary>
public enum TenantRetentionStep
{
    None,
    UpcomingNotice,
    PurgeDayNotice,
    PurgeRequest,
}

/// <summary>
/// V2-F5-L09 (DV2-09): calendario de retención de una oficina cerrada. Las fechas son invariantes de esta raíz: se
/// fijan al cerrar, solo la purga se pospone (con motivo) y cada aviso se anota una sola vez.
/// </summary>
public partial class Tenant
{
    public const int ExportWindowDays = 90;
    public const int PurgeAfterMonths = 12;
    public const int PurgeNoticeDays = 30;

    /// <summary>Tope de una retención legal, contado desde el cierre.</summary>
    public const int MaxRetentionYears = 7;

    public DateTime? ClosedAtUtc { get; private set; }
    public DateTime? ExportWindowEndsAtUtc { get; private set; }
    public DateTime? PurgeScheduledAtUtc { get; private set; }
    public DateTime? PurgeUpcomingNoticeAtUtc { get; private set; }
    public DateTime? PurgeDayNoticeAtUtc { get; private set; }
    public DateTime? PurgeRequestedAtUtc { get; private set; }

    /// <summary>Motivo de la última postergación (retención legal).</summary>
    public string? PurgeHoldReason { get; private set; }
    public DateTime? PurgePostponedAtUtc { get; private set; }

    [UserReference(
        UserReferenceKind.Provenance,
        Note = "Operador de plataforma que pospuso la purga; queda como registro histórico."
    )]
    public Guid? PurgePostponedByUserId { get; private set; }

    /// <summary>Cierre desde la consola: motivo, versión leída y calendario de retención.</summary>
    public Result Close(
        string? reason,
        string? reasonCode,
        string? ticketId,
        Guid actorUserId,
        long expectedVersion,
        DateTime nowUtc
    ) =>
        ChangeStatus(
            EnumTenantStatus.TenantStatus.Closed,
            reason,
            ticketId,
            actorUserId,
            expectedVersion,
            nowUtc,
            reasonCode
        );

    /// <summary>
    /// Pospone la purga (retención legal). Solo hacia adelante, antes de pedirla y hasta <see cref="MaxRetentionYears"/>
    /// desde el cierre. La ventana de exportación no cambia. Los avisos vuelven a salir para la nueva fecha.
    /// </summary>
    public Result PostponePurge(
        DateTime purgeAtUtc,
        string? reason,
        Guid actorUserId,
        long expectedVersion,
        DateTime nowUtc
    )
    {
        if (Kind == TenantKind.Platform)
            return Result.Failure(
                new Error("Tenant.PlatformProtected", "The reserved platform tenant cannot change status.")
            );
        if (Status != EnumTenantStatus.TenantStatus.Closed || ClosedAtUtc is null || PurgeScheduledAtUtc is null)
            return Result.Failure(new Error("Tenant.NotClosed", "Only a closed office has a purge date."));
        if (PurgeRequestedAtUtc is not null)
            return Result.Failure(
                new Error("Tenant.PurgeAlreadyRequested", "The purge of this office was already requested.")
            );
        if (expectedVersion != Version)
            return Result.Failure(VersionConflict);

        var parsedReason = PlatformReason.Create(reason);
        if (parsedReason.IsFailure)
            return Result.Failure(parsedReason.Error);

        var purgeAt = DateTime.SpecifyKind(purgeAtUtc, DateTimeKind.Utc);
        if (purgeAt <= PurgeScheduledAtUtc.Value || purgeAt > ClosedAtUtc.Value.AddYears(MaxRetentionYears))
            return Result.Failure(
                new Error(
                    "Tenant.PurgePostponeInvalid",
                    $"The new purge date must be later than the current one and at most {MaxRetentionYears} years after closing."
                )
            );

        PurgeScheduledAtUtc = purgeAt;
        PurgeUpcomingNoticeAtUtc = null;
        PurgeDayNoticeAtUtc = null;
        PurgeHoldReason = parsedReason.Value.Value;
        PurgePostponedAtUtc = nowUtc;
        PurgePostponedByUserId = actorUserId;
        Version++;
        return Result.Success();
    }

    /// <summary>
    /// Una pasada del job: anota el paso que toca hoy (como mucho uno) y lo devuelve. Aviso 30 días antes, aviso el día
    /// de la purga (fecha UTC) y, al vencer, la solicitud. Sin repetir: cada paso queda anotado.
    /// </summary>
    public TenantRetentionStep AdvanceRetention(DateTime nowUtc)
    {
        if (
            Status != EnumTenantStatus.TenantStatus.Closed
            || PurgeScheduledAtUtc is not { } purgeAt
            || PurgeRequestedAtUtc is not null
        )
            return TenantRetentionStep.None;

        if (nowUtc >= purgeAt.Date && PurgeDayNoticeAtUtc is null)
        {
            PurgeDayNoticeAtUtc = nowUtc;
            return TenantRetentionStep.PurgeDayNotice;
        }

        if (nowUtc >= purgeAt)
        {
            PurgeRequestedAtUtc = nowUtc;
            // Sube la versión: una postergación concurrente choca en vez de pisar la solicitud.
            Version++;
            return TenantRetentionStep.PurgeRequest;
        }

        if (nowUtc >= purgeAt.AddDays(-PurgeNoticeDays) && nowUtc < purgeAt.Date && PurgeUpcomingNoticeAtUtc is null)
        {
            PurgeUpcomingNoticeAtUtc = nowUtc;
            return TenantRetentionStep.UpcomingNotice;
        }

        return TenantRetentionStep.None;
    }

    private void ScheduleRetention(DateTime nowUtc)
    {
        ClosedAtUtc = nowUtc;
        ExportWindowEndsAtUtc = nowUtc.AddDays(ExportWindowDays);
        PurgeScheduledAtUtc = nowUtc.AddMonths(PurgeAfterMonths);
    }
}

using BuildingBlocks.Messaging.PlatformIntegrationEvents;
using BuildingBlocks.Persistence;
using BuildingBlocks.Platform.OperatorAudit;
using BuildingBlocks.Results;
using TaxVision.Auth.Application.Abstractions;
using TaxVision.Auth.Domain.Platform;
using Wolverine;

namespace TaxVision.Auth.Application.Platform.Incidents;

public sealed record RecordSecurityIncidentCommand(
    Guid RequestedByUserId,
    string? Title,
    DateTime DiscoveredAtUtc,
    SecurityIncidentSeverity Severity,
    SecurityIncidentDataEncryption DataEncryption,
    string? Reason,
    PlatformOperatorStamp? Operator = null
);

/// <summary>Oficina del alcance tal como la pide el operador: id, conteos por estado y motivo de «sin aviso».</summary>
public sealed record AffectedOfficeRequest(
    Guid TenantId,
    IReadOnlyDictionary<string, int>? AffectedByState,
    string? NoNoticeReason
);

public sealed record UpdateSecurityIncidentScopeCommand(
    Guid IncidentId,
    Guid RequestedByUserId,
    IReadOnlyList<AffectedOfficeRequest>? Offices,
    string? Reason,
    PlatformOperatorStamp? Operator = null
);

public sealed record ChangeSecurityIncidentStatusCommand(
    Guid IncidentId,
    Guid RequestedByUserId,
    SecurityIncidentStatus Status,
    string? Reason,
    PlatformOperatorStamp? Operator = null
);

public sealed record RequestIncidentOfficeNoticesCommand(
    Guid IncidentId,
    Guid RequestedByUserId,
    string? Reason,
    PlatformOperatorStamp? Operator = null
);

public sealed record RecordIncidentNoticeCommand(
    Guid IncidentId,
    Guid RequestedByUserId,
    SecurityIncidentNoticeKind Kind,
    DateTime SentAtUtc,
    string? Reference,
    Guid? OfficeTenantId,
    PlatformOperatorStamp? Operator = null
);

public sealed record CloseSecurityIncidentCommand(
    Guid IncidentId,
    Guid RequestedByUserId,
    string? Summary,
    PlatformOperatorStamp? Operator = null
);

/// <summary>Partes comunes: foto del incidente para la auditoría (sin título ni resumen) y guardar antes de publicar.</summary>
internal static class SecurityIncidentWrites
{
    public static object Snapshot(SecurityIncident incident) =>
        new
        {
            status = incident.Status.ToString(),
            severity = incident.Severity.ToString(),
            dataEncryption = incident.DataEncryption.ToString(),
            discoveredAtUtc = incident.DiscoveredAtUtc,
            officeCount = incident.Offices.Count,
            totalAffected = incident.TotalAffected,
            ftcNoticeRequired = incident.FtcNoticeRequired,
            noticeCount = incident.Notices.Count,
        };

    public static Result<PlatformOperatorActionRecordedIntegrationEvent?> Audit(
        PlatformOperatorStamp? stamp,
        string action,
        SecurityIncident incident,
        string? reason,
        object? before,
        object? after
    ) =>
        AuthOperatorAudit.Build(
            stamp,
            new PlatformOperatorAction(action, SecurityIncidentAudit.Resource, incident.Id.ToString())
            {
                Reason = reason,
                Before = before,
                After = after,
            }
        );

    public static async Task<Result<SecurityIncidentDetail>> SaveAsync(
        SecurityIncident incident,
        PlatformOperatorActionRecordedIntegrationEvent? record,
        IUnitOfWork unitOfWork,
        IMessageBus bus,
        CancellationToken ct
    )
    {
        await unitOfWork.SaveChangesAsync(ct);
        await AuthOperatorAudit.PublishAsync(bus, record);
        return Result.Success(SecurityIncidentDetail.From(incident));
    }

    public static Result<string> Reason(string? reason)
    {
        var parsed = PlatformReason.Create(reason);
        return parsed.IsSuccess ? Result.Success(parsed.Value.Value) : Result.Failure<string>(parsed.Error);
    }
}

/// <summary>Alta del incidente (Seguridad). Empieza en Open y sin alcance.</summary>
public static class RecordSecurityIncidentHandler
{
    public static async Task<Result<SecurityIncidentDetail>> Handle(
        RecordSecurityIncidentCommand command,
        ISecurityIncidentRepository incidents,
        IUnitOfWork unitOfWork,
        IMessageBus bus,
        CancellationToken ct
    )
    {
        var reason = SecurityIncidentWrites.Reason(command.Reason);
        if (reason.IsFailure)
            return Result.Failure<SecurityIncidentDetail>(reason.Error);

        var recorded = SecurityIncident.Record(
            command.Title,
            command.DiscoveredAtUtc,
            command.Severity,
            command.DataEncryption,
            command.RequestedByUserId,
            DateTime.UtcNow
        );
        if (recorded.IsFailure)
            return Result.Failure<SecurityIncidentDetail>(recorded.Error);
        var incident = recorded.Value;

        var record = SecurityIncidentWrites.Audit(
            command.Operator,
            SecurityIncidentAudit.Recorded,
            incident,
            reason.Value,
            null,
            SecurityIncidentWrites.Snapshot(incident)
        );
        if (record.IsFailure)
            return Result.Failure<SecurityIncidentDetail>(record.Error);

        await incidents.AddAsync(incident, ct);
        return await SecurityIncidentWrites.SaveAsync(incident, record.Value, unitOfWork, bus, ct);
    }
}

/// <summary>
/// Reemplaza el alcance: oficinas de cliente que existen en el registro local de Auth (nunca la de plataforma) con
/// sus conteos por estado. La auditoría lleva ids y totales, nunca nombres.
/// </summary>
public static class UpdateSecurityIncidentScopeHandler
{
    public static async Task<Result<SecurityIncidentDetail>> Handle(
        UpdateSecurityIncidentScopeCommand command,
        ISecurityIncidentRepository incidents,
        ITenantRegistry tenants,
        IUnitOfWork unitOfWork,
        IMessageBus bus,
        CancellationToken ct
    )
    {
        var reason = SecurityIncidentWrites.Reason(command.Reason);
        if (reason.IsFailure)
            return Result.Failure<SecurityIncidentDetail>(reason.Error);
        var requested = command.Offices ?? [];
        if (requested.Count > SecurityIncident.MaxOffices)
            return Result.Failure<SecurityIncidentDetail>(SecurityIncidentErrors.TooManyOffices);

        var incident = await incidents.GetAsync(command.IncidentId, ct);
        if (incident is null)
            return Result.Failure<SecurityIncidentDetail>(SecurityIncidentErrors.NotFound);

        var offices = new List<AffectedOfficeInput>(requested.Count);
        foreach (var office in requested)
        {
            var tenant = office.TenantId == Guid.Empty ? null : await tenants.GetByIdAsync(office.TenantId, ct);
            offices.Add(
                new AffectedOfficeInput(office.TenantId, tenant?.Kind, office.AffectedByState, office.NoNoticeReason)
            );
        }

        var before = SecurityIncidentWrites.Snapshot(incident);
        var updated = incident.UpdateScope(offices, DateTime.UtcNow);
        if (updated.IsFailure)
            return Result.Failure<SecurityIncidentDetail>(updated.Error);

        var record = SecurityIncidentWrites.Audit(
            command.Operator,
            SecurityIncidentAudit.ScopeUpdated,
            incident,
            reason.Value,
            before,
            new
            {
                totalAffected = incident.TotalAffected,
                ftcNoticeRequired = incident.FtcNoticeRequired,
                offices = incident
                    .Offices.Select(office => new
                    {
                        officeTenantId = office.OfficeTenantId,
                        totalAffected = office.AffectedByState.Total,
                        stateCount = office.AffectedByState.Counts.Count,
                        withoutNotice = office.NoNoticeReason is not null,
                    })
                    .ToList(),
            }
        );
        if (record.IsFailure)
            return Result.Failure<SecurityIncidentDetail>(record.Error);

        return await SecurityIncidentWrites.SaveAsync(incident, record.Value, unitOfWork, bus, ct);
    }
}

/// <summary>Avanza el estado un paso: Open → Contained → Notifying (cerrar va aparte).</summary>
public static class ChangeSecurityIncidentStatusHandler
{
    public static async Task<Result<SecurityIncidentDetail>> Handle(
        ChangeSecurityIncidentStatusCommand command,
        ISecurityIncidentRepository incidents,
        IUnitOfWork unitOfWork,
        IMessageBus bus,
        CancellationToken ct
    )
    {
        var reason = SecurityIncidentWrites.Reason(command.Reason);
        if (reason.IsFailure)
            return Result.Failure<SecurityIncidentDetail>(reason.Error);
        var incident = await incidents.GetAsync(command.IncidentId, ct);
        if (incident is null)
            return Result.Failure<SecurityIncidentDetail>(SecurityIncidentErrors.NotFound);

        var before = new { status = incident.Status.ToString() };
        var changed = incident.ChangeStatus(command.Status, DateTime.UtcNow);
        if (changed.IsFailure)
            return Result.Failure<SecurityIncidentDetail>(changed.Error);

        var record = SecurityIncidentWrites.Audit(
            command.Operator,
            SecurityIncidentAudit.StatusChanged,
            incident,
            reason.Value,
            before,
            new { status = incident.Status.ToString() }
        );
        if (record.IsFailure)
            return Result.Failure<SecurityIncidentDetail>(record.Error);

        return await SecurityIncidentWrites.SaveAsync(incident, record.Value, unitOfWork, bus, ct);
    }
}

/// <summary>
/// «Avisar a las oficinas»: marca cada oficina pendiente y deja un evento de dominio por oficina en la misma
/// transacción; el traductor los convierte en eventos de integración por el outbox.
/// </summary>
public static class RequestIncidentOfficeNoticesHandler
{
    public static async Task<Result<SecurityIncidentDetail>> Handle(
        RequestIncidentOfficeNoticesCommand command,
        ISecurityIncidentRepository incidents,
        IUnitOfWork unitOfWork,
        IMessageBus bus,
        CancellationToken ct
    )
    {
        var reason = SecurityIncidentWrites.Reason(command.Reason);
        if (reason.IsFailure)
            return Result.Failure<SecurityIncidentDetail>(reason.Error);
        var incident = await incidents.GetAsync(command.IncidentId, ct);
        if (incident is null)
            return Result.Failure<SecurityIncidentDetail>(SecurityIncidentErrors.NotFound);

        var requested = incident.RequestOfficeNotices(DateTime.UtcNow);
        if (requested.IsFailure)
            return Result.Failure<SecurityIncidentDetail>(requested.Error);

        var record = SecurityIncidentWrites.Audit(
            command.Operator,
            SecurityIncidentAudit.OfficeNoticesRequested,
            incident,
            reason.Value,
            null,
            new { officeTenantIds = requested.Value.Select(office => office.OfficeTenantId).ToList() }
        );
        if (record.IsFailure)
            return Result.Failure<SecurityIncidentDetail>(record.Error);

        return await SecurityIncidentWrites.SaveAsync(incident, record.Value, unitOfWork, bus, ct);
    }
}

/// <summary>Registra un aviso hecho fuera del sistema (a una oficina, a la FTC u otro), con su referencia externa.</summary>
public static class RecordIncidentNoticeHandler
{
    public static async Task<Result<SecurityIncidentDetail>> Handle(
        RecordIncidentNoticeCommand command,
        ISecurityIncidentRepository incidents,
        IUnitOfWork unitOfWork,
        IMessageBus bus,
        CancellationToken ct
    )
    {
        var incident = await incidents.GetAsync(command.IncidentId, ct);
        if (incident is null)
            return Result.Failure<SecurityIncidentDetail>(SecurityIncidentErrors.NotFound);

        var recorded = incident.RecordNotice(
            command.Kind,
            command.SentAtUtc,
            command.Reference,
            command.OfficeTenantId,
            command.RequestedByUserId,
            DateTime.UtcNow
        );
        if (recorded.IsFailure)
            return Result.Failure<SecurityIncidentDetail>(recorded.Error);
        var notice = recorded.Value;

        var record = SecurityIncidentWrites.Audit(
            command.Operator,
            SecurityIncidentAudit.NoticeRecorded,
            incident,
            null,
            null,
            new
            {
                noticeId = notice.Id,
                kind = notice.Kind.ToString(),
                sentAtUtc = notice.SentAtUtc,
                reference = notice.Reference,
                officeTenantId = notice.OfficeTenantId,
            }
        );
        if (record.IsFailure)
            return Result.Failure<SecurityIncidentDetail>(record.Error);

        return await SecurityIncidentWrites.SaveAsync(incident, record.Value, unitOfWork, bus, ct);
    }
}

/// <summary>Cierra con resumen. La auditoría guarda el largo del resumen, no su texto.</summary>
public static class CloseSecurityIncidentHandler
{
    public static async Task<Result<SecurityIncidentDetail>> Handle(
        CloseSecurityIncidentCommand command,
        ISecurityIncidentRepository incidents,
        IUnitOfWork unitOfWork,
        IMessageBus bus,
        CancellationToken ct
    )
    {
        var incident = await incidents.GetAsync(command.IncidentId, ct);
        if (incident is null)
            return Result.Failure<SecurityIncidentDetail>(SecurityIncidentErrors.NotFound);

        var before = SecurityIncidentWrites.Snapshot(incident);
        var closed = incident.Close(command.Summary, command.RequestedByUserId, DateTime.UtcNow);
        if (closed.IsFailure)
            return Result.Failure<SecurityIncidentDetail>(closed.Error);

        var record = SecurityIncidentWrites.Audit(
            command.Operator,
            SecurityIncidentAudit.Closed,
            incident,
            null,
            before,
            new
            {
                status = incident.Status.ToString(),
                closedAtUtc = incident.ClosedAtUtc,
                summaryLength = incident.ClosingSummary?.Length ?? 0,
            }
        );
        if (record.IsFailure)
            return Result.Failure<SecurityIncidentDetail>(record.Error);

        return await SecurityIncidentWrites.SaveAsync(incident, record.Value, unitOfWork, bus, ct);
    }
}

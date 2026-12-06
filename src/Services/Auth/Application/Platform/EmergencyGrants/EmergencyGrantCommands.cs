using BuildingBlocks.Authorization;
using BuildingBlocks.Common;
using BuildingBlocks.Messaging.PlatformIntegrationEvents;
using BuildingBlocks.Persistence;
using BuildingBlocks.Results;
using BuildingBlocks.Tenancy;
using TaxVision.Auth.Application.Abstractions;
using TaxVision.Auth.Application.Common;
using TaxVision.Auth.Application.Platform.Attestations;
using TaxVision.Auth.Domain.Platform;
using TaxVision.Auth.Domain.Users;
using Wolverine;

namespace TaxVision.Auth.Application.Platform.EmergencyGrants;

public sealed record RequestEmergencyGrantCommand(
    Guid RequestedByUserId,
    Guid TargetTenantId,
    Guid IncidentId,
    int DurationMinutes,
    string? Reason,
    string? TicketId,
    PlatformOperatorStamp? Operator = null
);

public sealed record ApproveEmergencyGrantCommand(
    Guid GrantId,
    Guid RequestedByUserId,
    string? Reason,
    PlatformOperatorStamp? Operator = null
);

public sealed record RejectEmergencyGrantCommand(
    Guid GrantId,
    Guid RequestedByUserId,
    string? Reason,
    PlatformOperatorStamp? Operator = null
);

public sealed record RevokeEmergencyGrantCommand(
    Guid GrantId,
    Guid RequestedByUserId,
    string? Reason,
    PlatformOperatorStamp? Operator = null
);

public sealed record ReleaseEmergencyGrantCommand(
    Guid GrantId,
    Guid RequestedByUserId,
    string? Reason,
    PlatformOperatorStamp? Operator = null
);

/// <summary>Partes comunes: auditoría con el sello, quién puede aprobar y el incidente abierto de esa oficina.</summary>
internal static class EmergencyGrantWrites
{
    public static Result<PlatformOperatorActionRecordedIntegrationEvent?> Audit(
        PlatformOperatorStamp? stamp,
        string action,
        EmergencyAccessGrant grant,
        string? reason,
        object? before
    ) =>
        AuthOperatorAudit.Build(
            stamp,
            new PlatformOperatorAction(action, EmergencyGrantAudit.Resource, grant.Id.ToString())
            {
                TargetTenantId = grant.TargetTenantId,
                Reason = reason,
                TicketId = grant.TicketId,
                Before = before,
                After = EmergencyGrantAudit.Snapshot(grant),
            }
        );

    public static Result<string> Reason(string? reason)
    {
        var parsed = BuildingBlocks.Platform.OperatorAudit.PlatformReason.Create(reason);
        return parsed.IsSuccess ? Result.Success(parsed.Value.Value) : Result.Failure<string>(parsed.Error);
    }

    public static bool IsActiveOperator(User? user) =>
        user is { IsActive: true, ActorType: UserActorType.PlatformAdmin } && user.TenantId == PlatformTenant.Id;

    /// <summary>Operador activo con el permiso de aprobar según sus roles (no por el bypass de plataforma).</summary>
    public static async Task<bool> MayApproveAsync(User? user, IRoleRepository roles, CancellationToken ct)
    {
        if (!IsActiveOperator(user))
            return false;
        var (_, permissions) = await UserAccessResolver.ResolveAsync(user!, roles, ct);
        return permissions.Contains(PlatformPermissions.SecurityEmergencyApprove, StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>Lectura previa de otro agregado: la concesión solo guarda el id del incidente.</summary>
    public static async Task<Result> IncidentOpenForAsync(
        ISecurityIncidentRepository incidents,
        Guid incidentId,
        Guid officeTenantId,
        CancellationToken ct
    )
    {
        var incident = incidentId == Guid.Empty ? null : await incidents.GetAsync(incidentId, ct);
        if (incident is null || incident.Status == SecurityIncidentStatus.Closed)
            return Result.Failure(EmergencyGrantErrors.IncidentNotOpen);
        return incident.IsOpenForOffice(officeTenantId)
            ? Result.Success()
            : Result.Failure(EmergencyGrantErrors.OfficeNotInIncident);
    }

    public static Result<EmergencyGrantResponse> Fail(Error error) => Result.Failure<EmergencyGrantResponse>(error);
}

/// <summary>
/// Un operador activo con MFA pide la concesión para una oficina de un incidente abierto. Con el aviso §7216 encendido
/// debe tener la firma vigente desde EE. UU. Una sola pedida o activa por operador y oficina.
/// </summary>
public static class RequestEmergencyGrantHandler
{
    public static async Task<Result<EmergencyGrantResponse>> Handle(
        RequestEmergencyGrantCommand command,
        IUserRepository users,
        ITenantRegistry tenants,
        ISecurityIncidentRepository incidents,
        IEmergencyAccessGrantRepository grants,
        OperatorAttestationCheck attestation,
        IUnitOfWork unitOfWork,
        IMessageBus bus,
        CancellationToken ct
    )
    {
        var requester = await users.GetByIdAsync(command.RequestedByUserId, ct);
        if (!EmergencyGrantWrites.IsActiveOperator(requester) || !requester!.MfaEnabled)
            return EmergencyGrantWrites.Fail(EmergencyGrantErrors.RequesterNotAllowed);
        var signed = await attestation.EnsureSignedInUnitedStatesAsync(requester.Id, ct);
        if (signed.IsFailure)
            return EmergencyGrantWrites.Fail(signed.Error);
        var incident = await EmergencyGrantWrites.IncidentOpenForAsync(
            incidents,
            command.IncidentId,
            command.TargetTenantId,
            ct
        );
        if (incident.IsFailure)
            return EmergencyGrantWrites.Fail(incident.Error);

        var office =
            command.TargetTenantId == Guid.Empty ? null : await tenants.GetByIdAsync(command.TargetTenantId, ct);
        if (await grants.HasOpenForAsync(requester.Id, command.TargetTenantId, ct))
            return EmergencyGrantWrites.Fail(EmergencyGrantErrors.AlreadyOpen);

        var requested = EmergencyAccessGrant.Request(
            requester.Id,
            command.TargetTenantId,
            office?.Kind,
            command.IncidentId,
            EmergencyAccessCapability.IncidentContainment,
            command.DurationMinutes,
            command.Reason,
            command.TicketId,
            DateTime.UtcNow
        );
        if (requested.IsFailure)
            return EmergencyGrantWrites.Fail(requested.Error);
        var grant = requested.Value;

        var record = EmergencyGrantWrites.Audit(
            command.Operator,
            EmergencyGrantAudit.Requested,
            grant,
            grant.Reason,
            null
        );
        if (record.IsFailure)
            return EmergencyGrantWrites.Fail(record.Error);

        await grants.AddAsync(grant, ct);
        await unitOfWork.SaveChangesAsync(ct);
        await AuthOperatorAudit.PublishAsync(bus, record.Value);
        return Result.Success(EmergencyGrantResponse.From(grant));
    }
}

/// <summary>
/// Otra persona con <c>platform.security.emergency.approve</c> la aprueba dentro del plazo. Se vuelven a comprobar el
/// incidente abierto de esa oficina y el aviso de las dos personas. Activa y publica el cambio de permisos.
/// </summary>
public static class ApproveEmergencyGrantHandler
{
    public static async Task<Result<EmergencyGrantResponse>> Handle(
        ApproveEmergencyGrantCommand command,
        IEmergencyAccessGrantRepository grants,
        IUserRepository users,
        IRoleRepository roles,
        ISecurityIncidentRepository incidents,
        IPlatformOwners owners,
        OperatorAttestationCheck attestation,
        ICorrelationContext correlation,
        IUnitOfWork unitOfWork,
        IMessageBus bus,
        CancellationToken ct
    )
    {
        var reason = EmergencyGrantWrites.Reason(command.Reason);
        if (reason.IsFailure)
            return EmergencyGrantWrites.Fail(reason.Error);
        var grant = await grants.GetAsync(command.GrantId, ct);
        if (grant is null)
            return EmergencyGrantWrites.Fail(EmergencyGrantErrors.NotFound);

        var approver = await users.GetByIdAsync(command.RequestedByUserId, ct);
        var mayApprove = await EmergencyGrantWrites.MayApproveAsync(approver, roles, ct);
        var now = DateTime.UtcNow;
        var decidable = grant.Decide(command.RequestedByUserId, mayApprove, now);
        if (decidable.IsFailure)
            return EmergencyGrantWrites.Fail(decidable.Error);

        // Aviso vigente desde EE. UU. de las dos personas.
        foreach (var person in new[] { command.RequestedByUserId, grant.RequesterUserId })
        {
            var signed = await attestation.EnsureSignedInUnitedStatesAsync(person, ct);
            if (signed.IsFailure)
                return EmergencyGrantWrites.Fail(signed.Error);
        }
        var incident = await EmergencyGrantWrites.IncidentOpenForAsync(
            incidents,
            grant.IncidentId,
            grant.TargetTenantId,
            ct
        );
        if (incident.IsFailure)
            return EmergencyGrantWrites.Fail(incident.Error);
        var requester = await users.GetByIdAsync(grant.RequesterUserId, ct);
        if (!EmergencyGrantWrites.IsActiveOperator(requester) || !requester!.MfaEnabled)
            return EmergencyGrantWrites.Fail(EmergencyGrantErrors.RequesterNotAllowed);

        var before = EmergencyGrantAudit.Snapshot(grant);
        var approved = grant.Approve(command.RequestedByUserId, mayApprove, now);
        if (approved.IsFailure)
            return EmergencyGrantWrites.Fail(approved.Error);

        var record = EmergencyGrantWrites.Audit(
            command.Operator,
            EmergencyGrantAudit.Approved,
            grant,
            reason.Value,
            before
        );
        if (record.IsFailure)
            return EmergencyGrantWrites.Fail(record.Error);

        await EmergencyGrantChanges.SaveAndPublishAsync(
            grant,
            requester!,
            record.Value,
            roles,
            grants,
            owners,
            unitOfWork,
            bus,
            correlation.CorrelationId,
            ct
        );
        return Result.Success(EmergencyGrantResponse.From(grant));
    }
}

/// <summary>Otra persona con el permiso de aprobar rechaza una solicitud pendiente, con motivo.</summary>
public static class RejectEmergencyGrantHandler
{
    public static async Task<Result<EmergencyGrantResponse>> Handle(
        RejectEmergencyGrantCommand command,
        IEmergencyAccessGrantRepository grants,
        IUserRepository users,
        IRoleRepository roles,
        IUnitOfWork unitOfWork,
        IMessageBus bus,
        CancellationToken ct
    )
    {
        var grant = await grants.GetAsync(command.GrantId, ct);
        if (grant is null)
            return EmergencyGrantWrites.Fail(EmergencyGrantErrors.NotFound);
        var approver = await users.GetByIdAsync(command.RequestedByUserId, ct);
        var mayApprove = await EmergencyGrantWrites.MayApproveAsync(approver, roles, ct);

        var before = EmergencyGrantAudit.Snapshot(grant);
        var rejected = grant.Reject(command.RequestedByUserId, mayApprove, command.Reason, DateTime.UtcNow);
        if (rejected.IsFailure)
            return EmergencyGrantWrites.Fail(rejected.Error);

        var record = EmergencyGrantWrites.Audit(
            command.Operator,
            EmergencyGrantAudit.Rejected,
            grant,
            grant.DecisionReason,
            before
        );
        if (record.IsFailure)
            return EmergencyGrantWrites.Fail(record.Error);

        await unitOfWork.SaveChangesAsync(ct);
        await AuthOperatorAudit.PublishAsync(bus, record.Value);
        return Result.Success(EmergencyGrantResponse.From(grant));
    }
}

/// <summary>Otra persona con el permiso de aprobar corta una concesión activa: el permiso desaparece en el acto.</summary>
public static class RevokeEmergencyGrantHandler
{
    public static async Task<Result<EmergencyGrantResponse>> Handle(
        RevokeEmergencyGrantCommand command,
        IEmergencyAccessGrantRepository grants,
        IUserRepository users,
        IRoleRepository roles,
        IPlatformOwners owners,
        ICorrelationContext correlation,
        IUnitOfWork unitOfWork,
        IMessageBus bus,
        CancellationToken ct
    )
    {
        var grant = await grants.GetAsync(command.GrantId, ct);
        if (grant is null)
            return EmergencyGrantWrites.Fail(EmergencyGrantErrors.NotFound);
        var actor = await users.GetByIdAsync(command.RequestedByUserId, ct);
        var mayApprove = await EmergencyGrantWrites.MayApproveAsync(actor, roles, ct);

        var before = EmergencyGrantAudit.Snapshot(grant);
        var revoked = grant.Revoke(command.RequestedByUserId, mayApprove, command.Reason, DateTime.UtcNow);
        if (revoked.IsFailure)
            return EmergencyGrantWrites.Fail(revoked.Error);

        return await EndAsync(
            grant,
            EmergencyGrantAudit.Revoked,
            before,
            command.Operator,
            users,
            roles,
            grants,
            owners,
            correlation,
            unitOfWork,
            bus,
            ct
        );
    }

    internal static async Task<Result<EmergencyGrantResponse>> EndAsync(
        EmergencyAccessGrant grant,
        string action,
        object before,
        PlatformOperatorStamp? stamp,
        IUserRepository users,
        IRoleRepository roles,
        IEmergencyAccessGrantRepository grants,
        IPlatformOwners owners,
        ICorrelationContext correlation,
        IUnitOfWork unitOfWork,
        IMessageBus bus,
        CancellationToken ct
    )
    {
        var record = EmergencyGrantWrites.Audit(stamp, action, grant, grant.EndReason, before);
        if (record.IsFailure)
            return EmergencyGrantWrites.Fail(record.Error);
        var requester = await users.GetByIdAsync(grant.RequesterUserId, ct);
        if (requester is null)
            return EmergencyGrantWrites.Fail(new Error("User.NotFound", "Operator does not exist."));

        await EmergencyGrantChanges.SaveAndPublishAsync(
            grant,
            requester,
            record.Value,
            roles,
            grants,
            owners,
            unitOfWork,
            bus,
            correlation.CorrelationId,
            ct
        );
        return Result.Success(EmergencyGrantResponse.From(grant));
    }
}

/// <summary>
/// Quien la pidió suelta su concesión activa antes de vencer, con motivo (decisión del dueño). No exige el permiso de
/// aprobar ni reautenticación: solo le quita acceso. Queda como <c>Released</c>, distinto de <c>Revoked</c>.
/// </summary>
public static class ReleaseEmergencyGrantHandler
{
    public static async Task<Result<EmergencyGrantResponse>> Handle(
        ReleaseEmergencyGrantCommand command,
        IEmergencyAccessGrantRepository grants,
        IUserRepository users,
        IRoleRepository roles,
        IPlatformOwners owners,
        ICorrelationContext correlation,
        IUnitOfWork unitOfWork,
        IMessageBus bus,
        CancellationToken ct
    )
    {
        var grant = await grants.GetAsync(command.GrantId, ct);
        if (grant is null)
            return EmergencyGrantWrites.Fail(EmergencyGrantErrors.NotFound);

        var before = EmergencyGrantAudit.Snapshot(grant);
        var released = grant.Release(command.RequestedByUserId, command.Reason, DateTime.UtcNow);
        if (released.IsFailure)
            return EmergencyGrantWrites.Fail(released.Error);

        return await RevokeEmergencyGrantHandler.EndAsync(
            grant,
            EmergencyGrantAudit.Released,
            before,
            command.Operator,
            users,
            roles,
            grants,
            owners,
            correlation,
            unitOfWork,
            bus,
            ct
        );
    }
}

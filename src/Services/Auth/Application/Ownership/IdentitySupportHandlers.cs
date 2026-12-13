using BuildingBlocks.Authorization;
using BuildingBlocks.Common;
using BuildingBlocks.Messaging.AuthIntegrationEvents;
using BuildingBlocks.Messaging.PlatformIntegrationEvents;
using BuildingBlocks.Persistence;
using BuildingBlocks.Results;
using BuildingBlocks.Tenancy;
using TaxVision.Auth.Application.Abstractions;
using TaxVision.Auth.Application.Common;
using TaxVision.Auth.Application.Mfa;
using TaxVision.Auth.Application.Platform;
using TaxVision.Auth.Application.Platform.Offices;
using TaxVision.Auth.Application.Sessions;
using TaxVision.Auth.Domain.Ownership;
using TaxVision.Auth.Domain.Users;
using Wolverine;

namespace TaxVision.Auth.Application.Ownership;

/// <summary>Piezas comunes: el operador que actúa, la oficina afectada, la auditoría y la vista del pedido.</summary>
internal static class IdentitySupportWrites
{
    /// <summary>Operador activo de la plataforma con MFA (D-34); el MFA reciente lo exige el endpoint.</summary>
    public static async Task<User?> OperatorAsync(IUserRepository users, Guid userId, CancellationToken ct) =>
        await users.GetByIdAsync(userId, ct)
            is { IsActive: true, ActorType: UserActorType.PlatformAdmin, MfaEnabled: true } user
        && user.TenantId == PlatformTenant.Id
            ? user
            : null;

    /// <summary>Sobre otro operador hace falta además el permiso de gestionar operadores.</summary>
    public static async Task<bool> MayActOnAsync(User actor, User target, IRoleRepository roles, CancellationToken ct)
    {
        if (target.ActorType != UserActorType.PlatformAdmin)
            return true;
        var (_, permissions) = await UserAccessResolver.ResolveAsync(actor, roles, ct);
        return permissions.Contains(PlatformPermissions.OperatorsManage, StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>La cuenta es de una oficina cliente o de la plataforma (operador).</summary>
    public static Task<Result> TargetOfficeAsync(User target, ITenantRegistry tenants, CancellationToken ct) =>
        target.TenantId == PlatformTenant.Id
            ? Task.FromResult(Result.Success())
            : PlatformOffice.RequireCustomerAsync(tenants, target.TenantId, ct);

    public static Result<PlatformOperatorActionRecordedIntegrationEvent?> Audit(
        PlatformOperatorStamp? stamp,
        string action,
        IdentitySupportRequest request,
        string? reason,
        object? before
    ) =>
        AuthOperatorAudit.Build(
            stamp,
            new PlatformOperatorAction(action, IdentitySupportAudit.Resource, request.Id.ToString())
            {
                TargetTenantId = request.TargetTenantId == PlatformTenant.Id ? null : request.TargetTenantId,
                Reason = reason,
                TicketId = request.TicketNumber,
                Before = before,
                After = IdentitySupportAudit.Snapshot(request),
            }
        );

    public static ValueTask AlertAsync(
        IMessageBus bus,
        Guid tenantId,
        Guid userId,
        string alertType,
        Guid actorUserId,
        IRequestContext request,
        ICorrelationContext correlation
    ) => OwnershipAudit.AlertAsync(bus, tenantId, userId, alertType, actorUserId, request, correlation);

    public static async Task<IdentitySupportRequestResponse> ViewAsync(
        IdentitySupportRequest request,
        IOwnershipRepository ownership,
        ITenantRegistry tenants,
        CancellationToken ct
    ) => (await ViewsAsync([request], ownership, tenants, ct))[0];

    public static async Task<IReadOnlyList<IdentitySupportRequestResponse>> ViewsAsync(
        IReadOnlyList<IdentitySupportRequest> requests,
        IOwnershipRepository ownership,
        ITenantRegistry tenants,
        CancellationToken ct
    )
    {
        var ids = requests
            .SelectMany(r => new[] { r.TargetUserId, r.RequestedByUserId, r.NewOwnerUserId, r.ClosedByUserId })
            .OfType<Guid>()
            .ToList();
        var users = await ownership.GetUsersAsync(ids, ct);
        var offices = new Dictionary<Guid, string?>();
        foreach (var tenantId in requests.Select(r => r.TargetTenantId).Distinct())
            offices[tenantId] = tenantId == PlatformTenant.Id ? null : (await tenants.GetByIdAsync(tenantId, ct))?.Name;

        return requests
            .Select(r =>
            {
                users.TryGetValue(r.TargetUserId, out var target);
                return new IdentitySupportRequestResponse(
                    r.Id,
                    r.Kind,
                    r.Status,
                    r.TargetTenantId,
                    offices[r.TargetTenantId],
                    r.TargetUserId,
                    OwnershipState.NameOf(users, r.TargetUserId),
                    target is null ? string.Empty : PlatformOffice.MaskEmail(target.Email),
                    target?.ActorType.ToString() ?? string.Empty,
                    r.NewOwnerUserId,
                    r.NewOwnerUserId is { } newOwner ? OwnershipState.NameOf(users, newOwner) : null,
                    r.TicketNumber,
                    r.Reason,
                    r.RequestedByUserId,
                    OwnershipState.NameOf(users, r.RequestedByUserId),
                    r.RequestedAtUtc,
                    r.EligibleAtUtc,
                    r.ClosedAtUtc,
                    r.ClosedByUserId,
                    r.ClosedByUserId is { } closedBy ? OwnershipState.NameOf(users, closedBy) : null,
                    r.CloseReason
                );
            })
            .ToList();
    }

    public static Result<IdentitySupportRequestResponse> Fail(Error error) =>
        Result.Failure<IdentitySupportRequestResponse>(error);
}

public static class ListIdentitySupportRequestsHandler
{
    public const int MaxRows = 200;

    public static async Task<IReadOnlyList<IdentitySupportRequestResponse>> Handle(
        ListIdentitySupportRequestsQuery query,
        IOwnershipRepository ownership,
        ITenantRegistry tenants,
        CancellationToken ct
    ) =>
        await IdentitySupportWrites.ViewsAsync(
            await ownership.ListRequestsAsync(query.Status, query.TenantId, query.UserId, MaxRows, ct),
            ownership,
            tenants,
            ct
        );
}

/// <summary>
/// "Reset two-step verification (support)" (D-31, procedimiento §2): el operador registra el pedido con ticket y
/// motivo; queda pendiente la espera y sale el aviso al correo de la cuenta. Solo dueño sin otro administrador u
/// operador; si la oficina tiene otro administrador, lo hace la oficina.
/// </summary>
public static class RequestSupportMfaResetHandler
{
    public static async Task<Result<IdentitySupportRequestResponse>> Handle(
        RequestSupportMfaResetCommand command,
        IUserRepository users,
        IRoleRepository roles,
        ITenantRegistry tenants,
        IOwnershipRepository ownership,
        IAuthAuditWriter audit,
        IRequestContext request,
        ICorrelationContext correlation,
        IUnitOfWork unitOfWork,
        IMessageBus bus,
        CancellationToken ct
    )
    {
        var now = DateTime.UtcNow;
        var actor = await IdentitySupportWrites.OperatorAsync(users, command.OperatorUserId, ct);
        if (actor is null)
            return IdentitySupportWrites.Fail(IdentitySupportErrors.OperatorNotAllowed);
        var target = await users.GetByIdAsync(command.TargetUserId, ct);
        if (target is null)
            return IdentitySupportWrites.Fail(IdentitySupportErrors.UserNotFound);
        if (!await IdentitySupportWrites.MayActOnAsync(actor, target, roles, ct))
            return IdentitySupportWrites.Fail(IdentitySupportErrors.OperatorNotAllowed);
        var office = await IdentitySupportWrites.TargetOfficeAsync(target, tenants, ct);
        if (office.IsFailure)
            return IdentitySupportWrites.Fail(office.Error);

        var policy = await ownership.GetPolicyAsync(ct) ?? IdentitySupportPolicy.CreateDefault(now);
        var created = IdentitySupportRequest.ForMfaReset(
            actor.Id,
            target,
            command.TicketNumber,
            command.Reason,
            now,
            policy.MfaResetWait
        );
        if (created.IsFailure)
            return IdentitySupportWrites.Fail(created.Error);
        if (await ownership.HasPendingRequestAsync(IdentitySupportRequestKind.MfaReset, target.Id, ct))
            return IdentitySupportWrites.Fail(IdentitySupportErrors.AlreadyPending);

        var supportRequest = created.Value;
        var record = IdentitySupportWrites.Audit(
            command.Operator,
            IdentitySupportAudit.MfaResetRequested,
            supportRequest,
            supportRequest.Reason,
            null
        );
        if (record.IsFailure)
            return IdentitySupportWrites.Fail(record.Error);

        await ownership.AddRequestAsync(supportRequest, ct);
        await IdentitySupportAudit.RecordOfficeAsync(
            audit,
            request,
            correlation.CorrelationId,
            supportRequest,
            actor.Id,
            IdentitySupportAudit.OfficeMfaResetRequested,
            ct
        );
        await unitOfWork.SaveChangesAsync(ct);
        await AuthOperatorAudit.PublishAsync(bus, record.Value);
        await IdentitySupportWrites.AlertAsync(
            bus,
            target.TenantId,
            target.Id,
            SecurityAlertType.MfaResetRequestedBySupport,
            actor.Id,
            request,
            correlation
        );
        return Result.Success(await IdentitySupportWrites.ViewAsync(supportRequest, ownership, tenants, ct));
    }
}

/// <summary>
/// "Change office owner (support)" (D-32 paso 3, procedimiento §3): el operador registra el pedido con ticket, motivo y
/// el administrador destino con MFA; sale el aviso al correo del dueño actual y se espera sin objeción.
/// </summary>
public static class RequestSupportOwnerChangeHandler
{
    public static async Task<Result<IdentitySupportRequestResponse>> Handle(
        RequestSupportOwnerChangeCommand command,
        IUserRepository users,
        IRoleRepository roles,
        ITenantRegistry tenants,
        IOwnershipRepository ownership,
        IAuthAuditWriter audit,
        IRequestContext request,
        ICorrelationContext correlation,
        IUnitOfWork unitOfWork,
        IMessageBus bus,
        CancellationToken ct
    )
    {
        var now = DateTime.UtcNow;
        var actor = await IdentitySupportWrites.OperatorAsync(users, command.OperatorUserId, ct);
        if (actor is null)
            return IdentitySupportWrites.Fail(IdentitySupportErrors.OperatorNotAllowed);
        var office = await PlatformOffice.RequireCustomerAsync(tenants, command.TenantId, ct);
        if (office.IsFailure)
            return IdentitySupportWrites.Fail(office.Error);
        var owner = await ownership.GetOwnerAsync(command.TenantId, ct);
        if (owner is null)
            return IdentitySupportWrites.Fail(OwnershipErrors.NotOwner);
        var newOwner = await users.GetByIdAsync(command.NewOwnerUserId, ct);
        if (newOwner is null)
            return IdentitySupportWrites.Fail(IdentitySupportErrors.UserNotFound);

        var policy = await ownership.GetPolicyAsync(ct) ?? IdentitySupportPolicy.CreateDefault(now);
        var created = IdentitySupportRequest.ForOwnerChange(
            actor.Id,
            owner,
            newOwner,
            command.TicketNumber,
            command.Reason,
            now,
            policy.OwnerChangeWait
        );
        if (created.IsFailure)
            return IdentitySupportWrites.Fail(created.Error);
        if (await ownership.GetPendingOwnerChangeAsync(command.TenantId, ct) is not null)
            return IdentitySupportWrites.Fail(IdentitySupportErrors.AlreadyPending);
        if (await ownership.GetOpenTransferAsync(command.TenantId, now, ct) is not null)
            return IdentitySupportWrites.Fail(OwnershipErrors.AlreadyOpen);

        var supportRequest = created.Value;
        var record = IdentitySupportWrites.Audit(
            command.Operator,
            IdentitySupportAudit.OwnerChangeRequested,
            supportRequest,
            supportRequest.Reason,
            null
        );
        if (record.IsFailure)
            return IdentitySupportWrites.Fail(record.Error);

        await ownership.AddRequestAsync(supportRequest, ct);
        await IdentitySupportAudit.RecordOfficeAsync(
            audit,
            request,
            correlation.CorrelationId,
            supportRequest,
            actor.Id,
            IdentitySupportAudit.OfficeOwnerChangeRequested,
            ct
        );
        await unitOfWork.SaveChangesAsync(ct);
        await AuthOperatorAudit.PublishAsync(bus, record.Value);
        await IdentitySupportWrites.AlertAsync(
            bus,
            owner.TenantId,
            owner.Id,
            SecurityAlertType.OwnerChangeRequestedBySupport,
            actor.Id,
            request,
            correlation
        );
        return Result.Success(await IdentitySupportWrites.ViewAsync(supportRequest, ownership, tenants, ct));
    }
}

/// <summary>
/// Otro operador lo aplica pasada la espera. Se vuelven a mirar las cuentas: el reset borra los factores, corta las
/// sesiones y exige configurar MFA en el siguiente inicio de sesión; el cambio de dueño pasa el puesto.
/// </summary>
public static class ApplyIdentitySupportRequestHandler
{
    public static async Task<Result<IdentitySupportRequestResponse>> Handle(
        ApplyIdentitySupportRequestCommand command,
        IUserRepository users,
        IRoleRepository roles,
        ITenantRegistry tenants,
        IOwnershipRepository ownership,
        IMfaRepository mfa,
        IUserLoginLock userLock,
        SessionAccessCutoff cutoff,
        IAuthAuditWriter audit,
        IRequestContext request,
        ICorrelationContext correlation,
        IUnitOfWork unitOfWork,
        IMessageBus bus,
        CancellationToken ct
    )
    {
        var now = DateTime.UtcNow;
        var actor = await IdentitySupportWrites.OperatorAsync(users, command.OperatorUserId, ct);
        if (actor is null)
            return IdentitySupportWrites.Fail(IdentitySupportErrors.OperatorNotAllowed);
        var supportRequest = await ownership.GetRequestAsync(command.RequestId, ct);
        if (supportRequest is null)
            return IdentitySupportWrites.Fail(IdentitySupportErrors.NotFound);
        var target = await users.GetByIdAsync(supportRequest.TargetUserId, ct);
        if (target is null)
            return IdentitySupportWrites.Fail(IdentitySupportErrors.UserNotFound);
        if (!await IdentitySupportWrites.MayActOnAsync(actor, target, roles, ct))
            return IdentitySupportWrites.Fail(IdentitySupportErrors.OperatorNotAllowed);

        var before = IdentitySupportAudit.Snapshot(supportRequest);
        var applied = supportRequest.Apply(actor.Id, now);
        if (applied.IsFailure)
            return IdentitySupportWrites.Fail(applied.Error);

        return supportRequest.Kind == IdentitySupportRequestKind.MfaReset
            ? await ResetMfaAsync(
                supportRequest,
                actor,
                target,
                before,
                command.Operator,
                users,
                ownership,
                tenants,
                mfa,
                userLock,
                cutoff,
                audit,
                request,
                correlation,
                unitOfWork,
                bus,
                now,
                ct
            )
            : await ChangeOwnerAsync(
                supportRequest,
                actor,
                target,
                before,
                command.Operator,
                users,
                ownership,
                tenants,
                audit,
                request,
                correlation,
                unitOfWork,
                bus,
                ct
            );
    }

    private static async Task<Result<IdentitySupportRequestResponse>> ResetMfaAsync(
        IdentitySupportRequest supportRequest,
        User actor,
        User target,
        object before,
        PlatformOperatorStamp? stamp,
        IUserRepository users,
        IOwnershipRepository ownership,
        ITenantRegistry tenants,
        IMfaRepository mfa,
        IUserLoginLock userLock,
        SessionAccessCutoff cutoff,
        IAuthAuditWriter audit,
        IRequestContext request,
        ICorrelationContext correlation,
        IUnitOfWork unitOfWork,
        IMessageBus bus,
        DateTime now,
        CancellationToken ct
    )
    {
        // Durante la espera pudo cambiar de dueño: entonces ya lo atiende su oficina.
        var allowed = IdentitySupportRequest.CheckMfaResetTarget(actor.Id, target);
        if (allowed.IsFailure)
            return IdentitySupportWrites.Fail(allowed.Error);
        var record = IdentitySupportWrites.Audit(
            stamp,
            IdentitySupportAudit.MfaResetApplied,
            supportRequest,
            supportRequest.Reason,
            before
        );
        if (record.IsFailure)
            return IdentitySupportWrites.Fail(record.Error);

        await userLock.AcquireAsync(target, ct);
        await MfaFactors.ClearAsync(target, mfa, ct);
        var revoked = await cutoff.ForUserAsync(target, IdentitySupportAudit.MfaResetBySupportReason, ct);
        await IdentitySupportAudit.RecordOfficeAsync(
            audit,
            request,
            correlation.CorrelationId,
            supportRequest,
            actor.Id,
            IdentitySupportAudit.OfficeMfaResetApplied,
            ct
        );
        await unitOfWork.SaveChangesAsync(ct);
        await AuthOperatorAudit.PublishAsync(bus, record.Value);
        await IdentitySupportWrites.AlertAsync(
            bus,
            target.TenantId,
            target.Id,
            SecurityAlertType.MfaResetBySupport,
            actor.Id,
            request,
            correlation
        );
        if (revoked > 0)
            await bus.PublishAsync(
                SessionEndedEvents.ForUser(
                    target.TenantId,
                    target.Id,
                    null,
                    IdentitySupportAudit.MfaResetBySupportReason,
                    now,
                    correlation.CorrelationId
                )
            );
        return Result.Success(await IdentitySupportWrites.ViewAsync(supportRequest, ownership, tenants, ct));
    }

    private static async Task<Result<IdentitySupportRequestResponse>> ChangeOwnerAsync(
        IdentitySupportRequest supportRequest,
        User actor,
        User currentOwner,
        object before,
        PlatformOperatorStamp? stamp,
        IUserRepository users,
        IOwnershipRepository ownership,
        ITenantRegistry tenants,
        IAuthAuditWriter audit,
        IRequestContext request,
        ICorrelationContext correlation,
        IUnitOfWork unitOfWork,
        IMessageBus bus,
        CancellationToken ct
    )
    {
        var newOwner = supportRequest.NewOwnerUserId is { } newOwnerId
            ? await users.GetByIdAsync(newOwnerId, ct)
            : null;
        if (newOwner is null)
            return IdentitySupportWrites.Fail(IdentitySupportErrors.UserNotFound);
        // El dueño o el administrador pudieron cambiar durante la espera.
        var allowed = IdentitySupportRequest.CheckOwnerChange(currentOwner, newOwner);
        if (allowed.IsFailure)
            return IdentitySupportWrites.Fail(allowed.Error);
        var record = IdentitySupportWrites.Audit(
            stamp,
            IdentitySupportAudit.OwnerChangeApplied,
            supportRequest,
            supportRequest.Reason,
            before
        );
        if (record.IsFailure)
            return IdentitySupportWrites.Fail(record.Error);

        var handed = User.HandOverOwnership(
            currentOwner,
            newOwner,
            actor.Id,
            $"Owner changed by support, ticket {supportRequest.TicketNumber}"
        );
        if (handed.IsFailure)
            return IdentitySupportWrites.Fail(handed.Error);
        await IdentitySupportAudit.RecordOfficeAsync(
            audit,
            request,
            correlation.CorrelationId,
            supportRequest,
            actor.Id,
            IdentitySupportAudit.OfficeOwnerChangeApplied,
            ct
        );
        await unitOfWork.SaveChangesAsync(ct);
        await AuthOperatorAudit.PublishAsync(bus, record.Value);
        await IdentitySupportWrites.AlertAsync(
            bus,
            currentOwner.TenantId,
            currentOwner.Id,
            SecurityAlertType.OwnerChangedBySupport,
            actor.Id,
            request,
            correlation
        );
        return Result.Success(await IdentitySupportWrites.ViewAsync(supportRequest, ownership, tenants, ct));
    }
}

/// <summary>Un operador cancela un pedido pendiente (objeción, identidad que no coincide); ya no se aplica.</summary>
public static class CancelIdentitySupportRequestHandler
{
    public static async Task<Result<IdentitySupportRequestResponse>> Handle(
        CancelIdentitySupportRequestCommand command,
        IUserRepository users,
        IRoleRepository roles,
        ITenantRegistry tenants,
        IOwnershipRepository ownership,
        IAuthAuditWriter audit,
        IRequestContext request,
        ICorrelationContext correlation,
        IUnitOfWork unitOfWork,
        IMessageBus bus,
        CancellationToken ct
    )
    {
        var actor = await IdentitySupportWrites.OperatorAsync(users, command.OperatorUserId, ct);
        if (actor is null)
            return IdentitySupportWrites.Fail(IdentitySupportErrors.OperatorNotAllowed);
        var supportRequest = await ownership.GetRequestAsync(command.RequestId, ct);
        if (supportRequest is null)
            return IdentitySupportWrites.Fail(IdentitySupportErrors.NotFound);
        var target = await users.GetByIdAsync(supportRequest.TargetUserId, ct);
        if (target is not null && !await IdentitySupportWrites.MayActOnAsync(actor, target, roles, ct))
            return IdentitySupportWrites.Fail(IdentitySupportErrors.OperatorNotAllowed);

        var before = IdentitySupportAudit.Snapshot(supportRequest);
        var cancelled = supportRequest.Cancel(actor.Id, command.Reason, DateTime.UtcNow);
        if (cancelled.IsFailure)
            return IdentitySupportWrites.Fail(cancelled.Error);
        var record = IdentitySupportWrites.Audit(
            command.Operator,
            IdentitySupportAudit.RequestCancelled,
            supportRequest,
            supportRequest.CloseReason,
            before
        );
        if (record.IsFailure)
            return IdentitySupportWrites.Fail(record.Error);

        await IdentitySupportAudit.RecordOfficeAsync(
            audit,
            request,
            correlation.CorrelationId,
            supportRequest,
            actor.Id,
            IdentitySupportAudit.OfficeRequestCancelled,
            ct
        );
        await unitOfWork.SaveChangesAsync(ct);
        await AuthOperatorAudit.PublishAsync(bus, record.Value);
        return Result.Success(await IdentitySupportWrites.ViewAsync(supportRequest, ownership, tenants, ct));
    }
}

public static class GetIdentitySupportPolicyHandler
{
    public static async Task<Result<IdentitySupportPolicyView>> Handle(
        GetIdentitySupportPolicyQuery query,
        IOwnershipRepository ownership,
        CancellationToken ct
    ) =>
        Result.Success(
            IdentitySupportPolicyView.From(
                await ownership.GetPolicyAsync(ct) ?? IdentitySupportPolicy.CreateDefault(DateTime.UtcNow)
            )
        );
}

/// <summary>Cambia los plazos con motivo; queda en la auditoría de plataforma con el antes y el después.</summary>
public static class UpdateIdentitySupportPolicyHandler
{
    public static async Task<Result<IdentitySupportPolicyView>> Handle(
        UpdateIdentitySupportPolicyCommand command,
        IOwnershipRepository ownership,
        IUnitOfWork unitOfWork,
        IMessageBus bus,
        CancellationToken ct
    )
    {
        var now = DateTime.UtcNow;
        var policy = await ownership.GetPolicyAsync(ct);
        var isNew = policy is null;
        policy ??= IdentitySupportPolicy.CreateDefault(now);
        var before = IdentitySupportPolicyView.From(policy);

        var changed = policy.Change(
            command.MfaResetWaitHours,
            command.OwnerChangeWaitDays,
            command.TransferAcceptDays,
            command.TransferRevertDays,
            command.Reason,
            command.ActorUserId,
            now
        );
        if (changed.IsFailure)
            return Result.Failure<IdentitySupportPolicyView>(changed.Error);

        var after = IdentitySupportPolicyView.From(policy);
        var record = AuthOperatorAudit.Build(
            command.Operator,
            new PlatformOperatorAction(IdentitySupportAudit.PolicyUpdated, nameof(IdentitySupportPolicy), "global")
            {
                Reason = AuthOperatorAudit.ReasonOf(command.Reason),
                Before = before with { UpdatedAtUtc = default },
                After = after with { UpdatedAtUtc = default },
            }
        );
        if (record.IsFailure)
            return Result.Failure<IdentitySupportPolicyView>(record.Error);

        if (isNew)
            await ownership.AddPolicyAsync(policy, ct);
        await unitOfWork.SaveChangesAsync(ct);
        await AuthOperatorAudit.PublishAsync(bus, record.Value);
        return Result.Success(after);
    }
}

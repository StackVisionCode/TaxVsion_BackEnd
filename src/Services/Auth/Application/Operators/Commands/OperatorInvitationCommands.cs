using System.Net;
using BuildingBlocks.Common;
using BuildingBlocks.Messaging.PlatformIntegrationEvents;
using BuildingBlocks.Persistence;
using BuildingBlocks.Platform.OperatorAudit;
using BuildingBlocks.Results;
using BuildingBlocks.Tenancy;
using Microsoft.Extensions.Options;
using TaxVision.Auth.Application.Abstractions;
using TaxVision.Auth.Application.ApplicationAccess.PortalAccounts;
using TaxVision.Auth.Application.Common;
using TaxVision.Auth.Application.Invitations.Commands;
using TaxVision.Auth.Domain.Invitations;
using TaxVision.Auth.Domain.Users;
using Wolverine;

namespace TaxVision.Auth.Application.Operators.Commands;

public sealed record InviteOperatorCommand(
    Guid RequestedByUserId,
    string Email,
    string? FirstName,
    string? LastName,
    IReadOnlyList<Guid>? RoleIds,
    string? Reason
);

/// <summary>Invitación de operador creada. Sin el token: solo viaja por correo (la de oficinas no cambia).</summary>
public sealed record OperatorInvitationResponse(
    Guid InvitationId,
    Guid TenantId,
    string Email,
    UserActorType ActorType,
    Guid? CustomerId,
    DateTime ExpiresAtUtc
)
{
    public static OperatorInvitationResponse From(CreateInvitationResponse created) =>
        new(
            created.InvitationId,
            created.TenantId,
            created.Email,
            created.ActorType,
            created.CustomerId,
            created.ExpiresAtUtc
        );
}

public sealed record ResendOperatorInvitationCommand(Guid InvitationId, Guid RequestedByUserId);

public sealed record RevokeOperatorInvitationCommand(Guid InvitationId, Guid RequestedByUserId, string? Reason);

/// <summary>
/// Alta de operadores solo por invitación (V2-F1-L10, DV2-03): reutiliza la invitación de la oficina de plataforma y
/// añade la auditoría de operador, sin el token y con el correo enmascarado.
/// </summary>
public static class OperatorInvitationHandlers
{
    public const string InvitedAction = "operator.invited";
    public const string ResentAction = "operator.invitation_resent";
    public const string RevokedAction = "operator.invitation_revoked";
    public const string AcceptedAction = "operator.invitation_accepted";

    public static readonly Error RoleRequired = new("Operator.RoleRequired", "An operator needs at least one role.");

    public static readonly Error NotFound = new("Invitation.NotFound", "Invitation does not exist.");

    internal static bool IsOperatorInvitation(Invitation? invitation) =>
        invitation is not null
        && invitation.TenantId == PlatformTenant.Id
        && invitation.ActorType == UserActorType.PlatformAdmin;

    public static Result<PlatformOperatorActionRecordedIntegrationEvent?> BuildAudit(
        PlatformAuditOptions options,
        Guid operatorUserId,
        IRequestContext request,
        ICorrelationContext correlation,
        string action,
        Guid invitationId,
        string? reason,
        object? after
    ) =>
        PlatformOperatorAudit.BuildFor(
            options,
            operatorUserId,
            IPAddress.TryParse(request.IpAddress, out var ip) ? ip : null,
            "Auth",
            new PlatformOperatorAction(action, "Invitation", invitationId.ToString())
            {
                TargetTenantId = PlatformTenant.Id,
                CorrelationId = correlation.CorrelationId,
                Reason = reason,
                After = after,
            }
        );

    /// <summary>Primera letra y dominio: la auditoría identifica la invitación sin guardar el correo.</summary>
    public static string MaskEmail(string email)
    {
        var at = email.IndexOf('@');
        return at <= 0 ? "***" : $"{email[0]}***{email[at..]}";
    }
}

public static class InviteOperatorHandler
{
    public static async Task<Result<OperatorInvitationResponse>> Handle(
        InviteOperatorCommand command,
        IUserRepository users,
        ITenantRegistry tenants,
        IInvitationRepository invitations,
        IInvitationTokenService tokens,
        IAccountTokenProtector tokenProtector,
        IRoleRepository roles,
        ITenantPlanLimitsStore planLimits,
        IAuthAuditWriter audit,
        IRequestContext request,
        ICorrelationContext correlation,
        IOptions<InvitationOptions> options,
        IOptions<PlatformAuditOptions> auditOptions,
        IUnitOfWork unitOfWork,
        IMessageBus bus,
        ApplicationAccessGate applicationAccess,
        PortalAccountLimitGuard portalAccounts,
        IPlatformOwners owners,
        CancellationToken ct
    )
    {
        var reason = PlatformReason.Create(command.Reason);
        if (reason.IsFailure)
            return Result.Failure<OperatorInvitationResponse>(reason.Error);

        var roleIds = command.RoleIds?.Distinct().ToList() ?? [];
        if (roleIds.Count == 0)
            return Result.Failure<OperatorInvitationResponse>(OperatorInvitationHandlers.RoleRequired);

        // Solo roles de la oficina de plataforma, y nunca el Owner (tiene su propio endpoint).
        var platformRoles = await roles.GetByIdsAsync(PlatformTenant.Id, roleIds, ct);
        if (platformRoles.Count != roleIds.Count || platformRoles.Any(role => role.TenantId != PlatformTenant.Id))
            return Result.Failure<OperatorInvitationResponse>(
                new Error("Role.NotFound", "One or more roles do not exist in the platform office.")
            );
        var ownerGuard = PlatformOwnerGuard.EnsureNotOwnerRole(platformRoles);
        if (ownerGuard.IsFailure)
            return Result.Failure<OperatorInvitationResponse>(ownerGuard.Error);
        var withinCaller = await PlatformGrantCeiling.EnsureWithinCallerAsync(
            command.RequestedByUserId,
            PlatformGrantCeiling.CodesOf(platformRoles, await roles.GetPermissionsCatalogAsync(ct)),
            roles,
            owners,
            ct
        );
        if (withinCaller.IsFailure)
            return Result.Failure<OperatorInvitationResponse>(withinCaller.Error);

        var created = await CreateInvitationHandler.Handle(
            new CreateInvitationCommand(
                command.RequestedByUserId,
                PlatformTenant.Id,
                command.Email,
                UserActorType.PlatformAdmin,
                null,
                roleIds,
                command.FirstName,
                command.LastName
            ),
            users,
            tenants,
            invitations,
            tokens,
            tokenProtector,
            roles,
            planLimits,
            audit,
            request,
            correlation,
            options,
            unitOfWork,
            bus,
            applicationAccess,
            portalAccounts,
            ct
        );
        if (created.IsFailure)
            return Result.Failure<OperatorInvitationResponse>(created.Error);

        var operatorAudit = OperatorInvitationHandlers.BuildAudit(
            auditOptions.Value,
            command.RequestedByUserId,
            request,
            correlation,
            OperatorInvitationHandlers.InvitedAction,
            created.Value.InvitationId,
            reason.Value.Value,
            new { email = OperatorInvitationHandlers.MaskEmail(created.Value.Email), roleIds }
        );
        if (operatorAudit.IsFailure)
            return Result.Failure<OperatorInvitationResponse>(operatorAudit.Error);
        if (operatorAudit.Value is { } record)
            await bus.PublishAsync(record);
        return Result.Success(OperatorInvitationResponse.From(created.Value));
    }
}

public static class ResendOperatorInvitationHandler
{
    public static async Task<Result> Handle(
        ResendOperatorInvitationCommand command,
        IInvitationRepository invitations,
        IUserRepository users,
        ITenantRegistry tenants,
        IInvitationTokenService tokens,
        IAccountTokenProtector tokenProtector,
        IAuthAuditWriter audit,
        IRequestContext request,
        ICorrelationContext correlation,
        IOptions<InvitationOptions> options,
        IOptions<PlatformAuditOptions> auditOptions,
        IUnitOfWork unitOfWork,
        IMessageBus bus,
        CancellationToken ct
    )
    {
        var invitation = await invitations.GetByIdAsync(command.InvitationId, ct);
        if (!OperatorInvitationHandlers.IsOperatorInvitation(invitation))
            return Result.Failure(OperatorInvitationHandlers.NotFound);

        var resent = await ResendInvitationHandler.Handle(
            new ResendInvitationCommand(command.InvitationId, command.RequestedByUserId, PlatformTenant.Id),
            invitations,
            users,
            tenants,
            tokens,
            tokenProtector,
            audit,
            request,
            correlation,
            options,
            unitOfWork,
            bus,
            ct
        );
        if (resent.IsFailure)
            return resent;

        var operatorAudit = OperatorInvitationHandlers.BuildAudit(
            auditOptions.Value,
            command.RequestedByUserId,
            request,
            correlation,
            OperatorInvitationHandlers.ResentAction,
            invitation!.Id,
            null,
            new { resendCount = invitation.ResendCount }
        );
        if (operatorAudit.IsFailure)
            return Result.Failure(operatorAudit.Error);
        if (operatorAudit.Value is { } record)
            await bus.PublishAsync(record);
        return Result.Success();
    }
}

public static class RevokeOperatorInvitationHandler
{
    public static async Task<Result> Handle(
        RevokeOperatorInvitationCommand command,
        IInvitationRepository invitations,
        IUserRepository users,
        IAuthAuditWriter audit,
        IRequestContext request,
        ICorrelationContext correlation,
        IOptions<PlatformAuditOptions> auditOptions,
        IUnitOfWork unitOfWork,
        IMessageBus bus,
        CancellationToken ct
    )
    {
        var reason = PlatformReason.Create(command.Reason);
        if (reason.IsFailure)
            return Result.Failure(reason.Error);

        var invitation = await invitations.GetByIdAsync(command.InvitationId, ct);
        if (!OperatorInvitationHandlers.IsOperatorInvitation(invitation))
            return Result.Failure(OperatorInvitationHandlers.NotFound);

        var operatorAudit = OperatorInvitationHandlers.BuildAudit(
            auditOptions.Value,
            command.RequestedByUserId,
            request,
            correlation,
            OperatorInvitationHandlers.RevokedAction,
            invitation!.Id,
            reason.Value.Value,
            new { status = InvitationStatus.Cancelled.ToString() }
        );
        if (operatorAudit.IsFailure)
            return Result.Failure(operatorAudit.Error);

        var cancelled = await CancelInvitationHandler.Handle(
            new CancelInvitationCommand(command.InvitationId, command.RequestedByUserId),
            invitations,
            users,
            audit,
            request,
            correlation,
            unitOfWork,
            ct
        );
        if (cancelled.IsFailure)
            return cancelled;

        if (operatorAudit.Value is { } record)
            await bus.PublishAsync(record);
        return Result.Success();
    }
}

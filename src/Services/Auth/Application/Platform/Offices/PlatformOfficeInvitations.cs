using System.Text.Json;
using BuildingBlocks.Common;
using BuildingBlocks.Messaging.AuthIntegrationEvents;
using BuildingBlocks.Messaging.PlatformIntegrationEvents;
using BuildingBlocks.Persistence;
using BuildingBlocks.Platform.OperatorAudit;
using BuildingBlocks.Results;
using Microsoft.Extensions.Options;
using TaxVision.Auth.Application.Abstractions;
using TaxVision.Auth.Application.Invitations.Commands;
using TaxVision.Auth.Domain.Audit;
using TaxVision.Auth.Domain.Invitations;
using TaxVision.Auth.Domain.Users;
using Wolverine;

namespace TaxVision.Auth.Application.Platform.Offices;

public sealed record ResendTenantInvitationCommand(
    Guid RequestedByUserId,
    Guid TenantId,
    Guid InvitationId,
    string? Reason,
    PlatformOperatorStamp? Operator = null
);

public sealed record CancelTenantInvitationCommand(
    Guid RequestedByUserId,
    Guid TenantId,
    Guid InvitationId,
    string? Reason,
    PlatformOperatorStamp? Operator = null
);

public sealed record PlatformTenantInvitationActionResponse(
    Guid InvitationId,
    string Status,
    int ResendCount,
    DateTime ExpiresAtUtc
);

/// <summary>
/// V2-F5-L05: reenviar o cancelar una invitación de personal a pedido de la oficina. Pasa por el agregado
/// <see cref="Invitation"/>; la oficina lo ve en su auditoría sin el id ni la IP del operador.
/// </summary>
public static class PlatformOfficeInvitations
{
    public const string Resource = "Invitation";
    public const string ResentAction = "tenant.invitation_resent";
    public const string CancelledAction = "tenant.invitation_cancelled";

    public static readonly Error NotFound = new("Invitation.NotFound", "Invitation does not exist.");

    /// <summary>Motivo, oficina cliente e invitación de personal de esa misma oficina.</summary>
    internal static async Task<Result<(Invitation Invitation, string Reason)>> LoadAsync(
        Guid tenantId,
        Guid invitationId,
        string? reason,
        ITenantRegistry tenants,
        IInvitationRepository invitations,
        CancellationToken ct
    )
    {
        var parsed = PlatformReason.Create(reason);
        if (parsed.IsFailure)
            return Result.Failure<(Invitation, string)>(parsed.Error);

        var office = await PlatformOffice.RequireCustomerAsync(tenants, tenantId, ct);
        if (office.IsFailure)
            return Result.Failure<(Invitation, string)>(office.Error);

        var invitation = await invitations.GetByIdAsync(invitationId, ct);
        if (invitation is null || invitation.TenantId != tenantId || !PlatformOffice.IsStaff(invitation.ActorType))
            return Result.Failure<(Invitation, string)>(NotFound);

        return Result.Success((invitation, parsed.Value.Value));
    }

    internal static Result<PlatformOperatorActionRecordedIntegrationEvent?> Audit(
        PlatformOperatorStamp? stamp,
        string action,
        Invitation invitation,
        string reason,
        object after
    ) =>
        AuthOperatorAudit.Build(
            stamp,
            new PlatformOperatorAction(action, Resource, invitation.Id.ToString())
            {
                TargetTenantId = invitation.TenantId,
                Reason = reason,
                After = after,
            }
        );

    /// <summary>Registro en la auditoría de la oficina, sin el id ni la IP del operador.</summary>
    internal static AuthAuditLog OfficeLog(Invitation invitation, string action, string? correlationId) =>
        AuthAuditLog.Record(
            invitation.TenantId,
            null,
            action,
            true,
            null,
            null,
            correlationId,
            targetType: Resource,
            targetId: invitation.Id,
            detailsJson: JsonSerializer.Serialize(new { origin = "platform" }),
            actorType: nameof(UserActorType.PlatformAdmin)
        );

    internal static PlatformTenantInvitationActionResponse Response(Invitation invitation) =>
        new(invitation.Id, invitation.Status.ToString(), invitation.ResendCount, invitation.ExpiresAtUtc);
}

public static class ResendTenantInvitationHandler
{
    public static async Task<Result<PlatformTenantInvitationActionResponse>> Handle(
        ResendTenantInvitationCommand command,
        ITenantRegistry tenants,
        IInvitationRepository invitations,
        IUserRepository users,
        IInvitationTokenService tokens,
        IAccountTokenProtector tokenProtector,
        IAuthAuditWriter audit,
        ICorrelationContext correlation,
        IOptions<InvitationOptions> options,
        IUnitOfWork unitOfWork,
        IMessageBus bus,
        CancellationToken ct
    )
    {
        var loaded = await PlatformOfficeInvitations.LoadAsync(
            command.TenantId,
            command.InvitationId,
            command.Reason,
            tenants,
            invitations,
            ct
        );
        if (loaded.IsFailure)
            return Result.Failure<PlatformTenantInvitationActionResponse>(loaded.Error);
        var (invitation, reason) = loaded.Value;

        // Se arma antes de cambiar nada: un sello inválido no deja la invitación reenviada sin registro.
        var record = PlatformOfficeInvitations.Audit(
            command.Operator,
            PlatformOfficeInvitations.ResentAction,
            invitation,
            reason,
            new { resendCount = invitation.ResendCount + 1 }
        );
        if (record.IsFailure)
            return Result.Failure<PlatformTenantInvitationActionResponse>(record.Error);

        var token = tokens.Generate();
        var reissued = invitation.Reissue(token.TokenHash, DateTime.UtcNow.AddDays(options.Value.ValidityDays));
        if (reissued.IsFailure)
            return Result.Failure<PlatformTenantInvitationActionResponse>(reissued.Error);

        var tenant = await tenants.GetByIdAsync(invitation.TenantId, ct);
        // El correo nombra a quien invitó en la oficina, nunca al operador.
        var inviter = invitation.InvitedByUserId is { } inviterId ? await users.GetByIdAsync(inviterId, ct) : null;

        await audit.AddAsync(
            PlatformOfficeInvitations.OfficeLog(
                invitation,
                AuthAuditAction.InvitationResent,
                correlation.CorrelationId
            ),
            ct
        );
        await unitOfWork.SaveChangesAsync(ct);

        var tokenFields = tokenProtector.Seal(
            AuthTokenPayloadSchemas.Invitation,
            AuthTokenPayloadSchemas.InvitationBinding(invitation.TenantId, invitation.Id),
            token.RawToken
        );
        await bus.PublishAsync(
            new InvitationCreatedIntegrationEvent
            {
                TenantId = invitation.TenantId,
                InvitationId = invitation.Id,
                Email = invitation.Email,
                ActorType = invitation.ActorType.ToString(),
                RawToken = tokenFields.RawToken,
                ProtectedToken = tokenFields.ProtectedToken,
                ExpiresAtUtc = invitation.ExpiresAtUtc,
                TenantName = tenant?.Name,
                TenantSubdomain = tenant?.SubDomain,
                InviterName = inviter is null ? tenant?.Name : $"{inviter.Name} {inviter.LastName}",
                IsResend = true,
                CorrelationId = correlation.CorrelationId,
            }
        );
        await AuthOperatorAudit.PublishAsync(bus, record.Value);
        return Result.Success(PlatformOfficeInvitations.Response(invitation));
    }
}

public static class CancelTenantInvitationHandler
{
    public static async Task<Result<PlatformTenantInvitationActionResponse>> Handle(
        CancelTenantInvitationCommand command,
        ITenantRegistry tenants,
        IInvitationRepository invitations,
        IAuthAuditWriter audit,
        ICorrelationContext correlation,
        IUnitOfWork unitOfWork,
        IMessageBus bus,
        CancellationToken ct
    )
    {
        var loaded = await PlatformOfficeInvitations.LoadAsync(
            command.TenantId,
            command.InvitationId,
            command.Reason,
            tenants,
            invitations,
            ct
        );
        if (loaded.IsFailure)
            return Result.Failure<PlatformTenantInvitationActionResponse>(loaded.Error);
        var (invitation, reason) = loaded.Value;

        var record = PlatformOfficeInvitations.Audit(
            command.Operator,
            PlatformOfficeInvitations.CancelledAction,
            invitation,
            reason,
            new { status = InvitationStatus.Cancelled.ToString() }
        );
        if (record.IsFailure)
            return Result.Failure<PlatformTenantInvitationActionResponse>(record.Error);

        var cancelled = invitation.Cancel(command.RequestedByUserId, DateTime.UtcNow);
        if (cancelled.IsFailure)
            return Result.Failure<PlatformTenantInvitationActionResponse>(cancelled.Error);

        await audit.AddAsync(
            PlatformOfficeInvitations.OfficeLog(
                invitation,
                AuthAuditAction.InvitationCancelled,
                correlation.CorrelationId
            ),
            ct
        );
        await unitOfWork.SaveChangesAsync(ct);
        await AuthOperatorAudit.PublishAsync(bus, record.Value);
        return Result.Success(PlatformOfficeInvitations.Response(invitation));
    }
}

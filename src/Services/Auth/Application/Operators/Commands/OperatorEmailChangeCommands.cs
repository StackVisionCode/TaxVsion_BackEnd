using System.Net;
using BuildingBlocks.Common;
using BuildingBlocks.Messaging.PlatformIntegrationEvents;
using BuildingBlocks.Persistence;
using BuildingBlocks.Platform.OperatorAudit;
using BuildingBlocks.Results;
using BuildingBlocks.Tenancy;
using Microsoft.Extensions.Options;
using TaxVision.Auth.Application.Abstractions;
using TaxVision.Auth.Application.Common;
using TaxVision.Auth.Application.Credentials.Administration;
using TaxVision.Auth.Domain.Audit;
using TaxVision.Auth.Domain.Users;
using Wolverine;

namespace TaxVision.Auth.Application.Operators.Commands;

public sealed record RequestOperatorEmailChangeCommand(
    Guid TargetUserId,
    Guid RequestedByUserId,
    string? NewEmail,
    string? Reason
);

/// <summary>Link enviado al correo nuevo; vence en <see cref="ExpiresAtUtc"/>. El login sigue con el anterior.</summary>
public sealed record OperatorEmailChangeResponse(DateTime ExpiresAtUtc);

/// <summary>
/// Un Owner o Administrator cambia el email de otro operador: link al correo nuevo y aviso al anterior. El login no
/// cambia hasta confirmar; al confirmar se cierran sus sesiones (<c>ConfirmEmailChangeHandler</c>). Guarda antes de
/// publicar.
/// </summary>
public static class OperatorEmailChangeHandler
{
    public const string Action = "operator.email_change_requested";

    public static readonly Error SelfChange = new(
        "Platform.SelfEmailChange",
        "You can't change your own email here. Ask another owner or administrator."
    );

    public static readonly Error OperatorInactive = new(
        "Platform.OperatorInactive",
        "Reactivate the operator before changing the email."
    );

    public static async Task<Result<OperatorEmailChangeResponse>> Handle(
        RequestOperatorEmailChangeCommand command,
        IUserRepository users,
        ICredentialTokenRepository credentials,
        ISecureTokenService tokens,
        IAccountTokenProtector tokenProtector,
        ITenantRegistry tenants,
        IAuthAuditWriter audit,
        IRequestContext request,
        ICorrelationContext correlation,
        IOptions<CredentialAdministrationOptions> credentialOptions,
        IOptions<PlatformAuditOptions> auditOptions,
        IUnitOfWork unitOfWork,
        IMessageBus bus,
        IPlatformOwners owners,
        CancellationToken ct
    )
    {
        var reason = PlatformReason.Create(command.Reason);
        if (reason.IsFailure)
            return Result.Failure<OperatorEmailChangeResponse>(reason.Error);
        var target = await TargetAsync(command, users, owners, ct);
        if (target.IsFailure)
            return Result.Failure<OperatorEmailChangeResponse>(target.Error);
        var newEmail = await OfficeEmailChange.ValidateAsync(target.Value, command.NewEmail, users, ct);
        if (newEmail.IsFailure)
            return Result.Failure<OperatorEmailChangeResponse>(newEmail.Error);
        var operatorAudit = OperatorAudit(
            command,
            target.Value,
            newEmail.Value,
            reason.Value.Value,
            request,
            correlation,
            auditOptions
        );
        if (operatorAudit.IsFailure)
            return Result.Failure<OperatorEmailChangeResponse>(operatorAudit.Error);

        var (verification, requested) = await OfficeEmailChange.IssueAsync(
            target.Value,
            newEmail.Value,
            command.RequestedByUserId,
            OfficeEmailChange.LinkLifetime(credentialOptions.Value),
            credentials,
            tokens,
            tokenProtector,
            tenants,
            correlation.CorrelationId,
            ct
        );
        // Sin correos en la auditoría: el nuevo queda solo en la verificación.
        await audit.AddAsync(
            AuthAuditLog.Record(
                PlatformTenant.Id,
                command.RequestedByUserId,
                AuthAuditAction.EmailChangeRequestedByPlatformOwner,
                true,
                request.IpAddress,
                request.UserAgent,
                correlation.CorrelationId,
                "User",
                target.Value.Id
            ),
            ct
        );
        await unitOfWork.SaveChangesAsync(ct);
        await bus.PublishAsync(requested);
        if (operatorAudit.Value is { } record)
            await bus.PublishAsync(record);
        return Result.Success(new OperatorEmailChangeResponse(verification.ExpiresAtUtc));
    }

    // Otro operador, activo, y solo un Owner actúa sobre otro Owner.
    private static async Task<Result<User>> TargetAsync(
        RequestOperatorEmailChangeCommand command,
        IUserRepository users,
        IPlatformOwners owners,
        CancellationToken ct
    )
    {
        if (command.TargetUserId == command.RequestedByUserId)
            return Result.Failure<User>(SelfChange);
        var target = await users.GetByIdAsync(command.TargetUserId, ct);
        if (target is null || target.TenantId != PlatformTenant.Id || target.ActorType != UserActorType.PlatformAdmin)
            return Result.Failure<User>(CredentialAdministrationErrors.NotFound);
        if (!target.IsActive)
            return Result.Failure<User>(OperatorInactive);
        var manage = await PlatformOwnerGuard.EnsureCanManageAsync(
            PlatformTenant.Id,
            command.RequestedByUserId,
            target.Id,
            owners,
            ct
        );
        return manage.IsFailure ? Result.Failure<User>(manage.Error) : Result.Success(target);
    }

    private static Result<PlatformOperatorActionRecordedIntegrationEvent?> OperatorAudit(
        RequestOperatorEmailChangeCommand command,
        User target,
        string newEmail,
        string reason,
        IRequestContext request,
        ICorrelationContext correlation,
        IOptions<PlatformAuditOptions> auditOptions
    ) =>
        PlatformOperatorAudit.BuildFor(
            auditOptions.Value,
            command.RequestedByUserId,
            IPAddress.TryParse(request.IpAddress, out var ip) ? ip : null,
            "Auth",
            new PlatformOperatorAction(Action, "User", target.Id.ToString())
            {
                TargetTenantId = PlatformTenant.Id,
                CorrelationId = correlation.CorrelationId,
                Reason = reason,
                // Correos enmascarados, igual que en la invitación.
                Before = new { email = OperatorInvitationHandlers.MaskEmail(target.Email) },
                After = new { email = OperatorInvitationHandlers.MaskEmail(newEmail) },
            }
        );
}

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
using TaxVision.Auth.Application.Credentials;
using TaxVision.Auth.Application.Credentials.Administration;
using TaxVision.Auth.Domain.Audit;
using TaxVision.Auth.Domain.Credentials;
using TaxVision.Auth.Domain.Users;
using Wolverine;

namespace TaxVision.Auth.Application.Operators.Commands;

public sealed record SendOperatorPasswordResetLinkCommand(Guid TargetUserId, Guid RequestedByUserId, string? Reason);

/// <summary>Credenciales de operadores: sin autoservicio (D-19), un Owner manda el link de clave nueva.</summary>
public static class OperatorCredentialHandlers
{
    public const string PasswordResetLinkSentAction = "operator.password_reset_link_sent";

    public static readonly Error SelfReset = new(
        "Platform.SelfCredentialReset",
        "You can't send a reset link to yourself. Ask another owner."
    );

    public static readonly Error OperatorInactive = new(
        "Platform.OperatorInactive",
        "Reactivate the operator before sending a reset link."
    );
}

/// <summary>
/// Link para que el operador ponga una clave nueva en la consola. Mismas reglas que el link de la oficina (vida,
/// idempotencia de 60 s, tope diario, token sellado); al usarlo se cierran sus sesiones y el MFA sigue igual.
/// Guarda antes de publicar.
/// </summary>
public static class SendOperatorPasswordResetLinkHandler
{
    public static async Task<Result<ResetLinkIssuedResponse>> Handle(
        SendOperatorPasswordResetLinkCommand command,
        IUserRepository users,
        ICredentialTokenRepository credentials,
        ISecureTokenService tokens,
        IAccountTokenProtector tokenProtector,
        ITenantRegistry tenants,
        IUserLoginLock userLock,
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
            return Result.Failure<ResetLinkIssuedResponse>(reason.Error);
        if (command.TargetUserId == command.RequestedByUserId)
            return Result.Failure<ResetLinkIssuedResponse>(OperatorCredentialHandlers.SelfReset);

        var target = await users.GetByIdAsync(command.TargetUserId, ct);
        if (target is null || target.TenantId != PlatformTenant.Id || target.ActorType != UserActorType.PlatformAdmin)
            return Result.Failure<ResetLinkIssuedResponse>(CredentialAdministrationErrors.NotFound);
        if (!target.IsActive)
            return Result.Failure<ResetLinkIssuedResponse>(OperatorCredentialHandlers.OperatorInactive);

        // Solo un Owner actúa sobre otro Owner.
        var manage = await PlatformOwnerGuard.EnsureCanManageAsync(
            PlatformTenant.Id,
            command.RequestedByUserId,
            target.Id,
            owners,
            ct
        );
        if (manage.IsFailure)
            return Result.Failure<ResetLinkIssuedResponse>(manage.Error);

        var operatorAudit = PlatformOperatorAudit.BuildFor(
            auditOptions.Value,
            command.RequestedByUserId,
            IPAddress.TryParse(request.IpAddress, out var ip) ? ip : null,
            "Auth",
            new PlatformOperatorAction(
                OperatorCredentialHandlers.PasswordResetLinkSentAction,
                "User",
                target.Id.ToString()
            )
            {
                TargetTenantId = PlatformTenant.Id,
                CorrelationId = correlation.CorrelationId,
                Reason = reason.Value.Value,
            }
        );
        if (operatorAudit.IsFailure)
            return Result.Failure<ResetLinkIssuedResponse>(operatorAudit.Error);

        var issued = await PasswordResetIssuer.IssueByOfficeAsync(
            target,
            ResetOrigin.Administrative,
            command.RequestedByUserId,
            credentialOptions.Value,
            credentials,
            tokens,
            tokenProtector,
            tenants,
            userLock,
            request.IpAddress,
            correlation.CorrelationId,
            ct,
            requestedByRole: PasswordResetIssuer.PlatformOwnerRole
        );
        if (issued.IsFailure)
            return Result.Failure<ResetLinkIssuedResponse>(issued.Error);

        var issue = issued.Value;
        var response = new ResetLinkIssuedResponse(issue.Outcome, issue.Token.Id, issue.Token.ExpiresAtUtc);
        // Pedido repetido < 60 s: se devuelve el pendiente, sin otro correo ni otra fila.
        if (issue.Event is null)
            return Result.Success(response);

        await audit.AddAsync(
            AuthAuditLog.Record(
                PlatformTenant.Id,
                command.RequestedByUserId,
                AuthAuditAction.PasswordResetSentByPlatformOwner,
                true,
                request.IpAddress,
                request.UserAgent,
                correlation.CorrelationId,
                "User",
                target.Id
            ),
            ct
        );
        await unitOfWork.SaveChangesAsync(ct);
        await bus.PublishAsync(issue.Event);
        if (operatorAudit.Value is { } record)
            await bus.PublishAsync(record);
        return Result.Success(response);
    }
}

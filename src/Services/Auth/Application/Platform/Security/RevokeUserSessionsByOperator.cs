using System.Text.Json;
using BuildingBlocks.Common;
using BuildingBlocks.Messaging.AuthIntegrationEvents;
using BuildingBlocks.Messaging.PlatformIntegrationEvents;
using BuildingBlocks.Persistence;
using BuildingBlocks.Platform.OperatorAudit;
using BuildingBlocks.Results;
using TaxVision.Auth.Application.Abstractions;
using TaxVision.Auth.Application.Common;
using TaxVision.Auth.Application.Platform.Offices;
using TaxVision.Auth.Application.Sessions;
using TaxVision.Auth.Domain.Audit;
using TaxVision.Auth.Domain.Users;
using Wolverine;

namespace TaxVision.Auth.Application.Platform.Security;

public sealed record RevokeUserSessionsByOperatorCommand(
    Guid RequestedByUserId,
    Guid TenantId,
    Guid UserId,
    string? Reason,
    PlatformOperatorStamp? Operator = null
);

public sealed record RevokeUserSessionsByOperatorResponse(Guid TenantId, Guid UserId, int SessionsRevoked);

/// <summary>
/// V2-F5-L07: corte de las sesiones de un usuario de una oficina cliente, a pedido de esa oficina. Reutiliza
/// <see cref="SessionAccessCutoff"/>; guarda y después publica <c>SessionEnded</c>, la auditoría y la alerta de
/// seguridad a la oficina.
/// </summary>
public static class RevokeUserSessionsByOperatorHandler
{
    public const string CutoffReason = "platform_security_revoke";
    public const string AuditAction = "security.user_sessions_revoked";
    public const string AuditResource = "User";

    public static readonly Error UserNotFound = new("User.NotFound", "User does not exist in this office.");

    public static async Task<Result<RevokeUserSessionsByOperatorResponse>> Handle(
        RevokeUserSessionsByOperatorCommand command,
        ITenantRegistry tenants,
        IUserRepository users,
        SessionAccessCutoff cutoff,
        IAuthAuditWriter audit,
        ICorrelationContext correlation,
        IUnitOfWork unitOfWork,
        IMessageBus bus,
        CancellationToken ct
    )
    {
        var reason = PlatformReason.Create(command.Reason);
        if (reason.IsFailure)
            return Fail(reason.Error);

        var office = await PlatformOffice.RequireCustomerAsync(tenants, command.TenantId, ct);
        if (office.IsFailure)
            return Fail(office.Error);

        var user = await users.GetByIdAsync(command.UserId, ct);
        if (user is null || user.TenantId != command.TenantId)
            return Fail(UserNotFound);

        // Se arma antes de cortar: un sello inválido no deja sesiones cortadas sin registro.
        var probe = Audit(command, reason.Value.Value, null);
        if (probe.IsFailure)
            return Fail(probe.Error);

        var now = DateTime.UtcNow;
        var revoked = await cutoff.ForUserAsync(user, CutoffReason, ct);
        await audit.AddAsync(
            AuthAuditLog.Record(
                user.TenantId,
                null,
                AuthAuditAction.AllSessionsRevoked,
                true,
                null,
                null,
                correlation.CorrelationId,
                targetType: AuditResource,
                targetId: user.Id,
                detailsJson: JsonSerializer.Serialize(new { origin = "platform", sessionsRevoked = revoked }),
                actorType: nameof(UserActorType.PlatformAdmin)
            ),
            ct
        );

        var record = Audit(command, reason.Value.Value, new { sessionsRevoked = revoked });
        if (record.IsFailure)
            return Fail(record.Error);

        await unitOfWork.SaveChangesAsync(ct);
        await AuthOperatorAudit.PublishAsync(bus, record.Value);
        if (revoked > 0)
        {
            await bus.PublishAsync(
                SessionEndedEvents.ForUser(user.TenantId, user.Id, null, CutoffReason, now, correlation.CorrelationId)
            );
            // Aviso al usuario y a los administradores de la oficina (kind auth.security_alert).
            await bus.PublishAsync(
                new SecurityAlertIntegrationEvent
                {
                    TenantId = user.TenantId,
                    UserId = user.Id,
                    AlertType = SecurityAlertType.SessionsRevokedByPlatform,
                    OccurredOn = now,
                    CorrelationId = correlation.CorrelationId,
                    DetailsJson = JsonSerializer.Serialize(new { origin = "platform", sessionsRevoked = revoked }),
                }
            );
        }

        return Result.Success(new RevokeUserSessionsByOperatorResponse(user.TenantId, user.Id, revoked));
    }

    private static Result<PlatformOperatorActionRecordedIntegrationEvent?> Audit(
        RevokeUserSessionsByOperatorCommand command,
        string reason,
        object? after
    ) =>
        AuthOperatorAudit.Build(
            command.Operator,
            new PlatformOperatorAction(AuditAction, AuditResource, command.UserId.ToString())
            {
                TargetTenantId = command.TenantId,
                Reason = reason,
                After = after,
            }
        );

    private static Result<RevokeUserSessionsByOperatorResponse> Fail(Error error) =>
        Result.Failure<RevokeUserSessionsByOperatorResponse>(error);
}

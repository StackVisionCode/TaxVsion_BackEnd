using System.Security.Cryptography;
using System.Text;
using BuildingBlocks.Common;
using BuildingBlocks.Messaging.AuthIntegrationEvents;
using BuildingBlocks.Messaging.PlatformIntegrationEvents;
using BuildingBlocks.Platform.OperatorAudit;
using BuildingBlocks.Results;
using BuildingBlocks.Tenancy;
using Microsoft.Extensions.DependencyInjection;
using TaxVision.Auth.Application.Abstractions;
using TaxVision.Auth.Application.Common;
using TaxVision.Auth.Application.Sessions;
using TaxVision.Auth.Domain.Platform;
using Wolverine;

namespace TaxVision.Auth.Application.Platform.Incidents;

public sealed record RevokeTenantSessionsCommand(
    Guid RequestedByUserId,
    Guid TenantId,
    Guid GrantId,
    string? Reason,
    PlatformOperatorStamp? Operator = null
);

public sealed record RevokeTenantSessionsResponse(
    Guid TenantId,
    int UsersAffected,
    int SessionsRevoked,
    int UsersFailed
);

/// <summary>Contención de incidentes (V2-F3-L03): corte de un usuario, auditoría y aviso a la oficina.</summary>
public static class TenantSessionContainment
{
    public const string CutoffReason = "incident_containment";
    public const string AuditResource = "TenantSessions";
    public const string AuditAction = "incident.sessions_revoked";

    /// <summary>
    /// Una unidad: corta todas las sesiones del usuario y avisa <c>SessionEnded</c> por el outbox de la unidad.
    /// Devuelve cuántas cortó; 0 si el usuario ya no es de la oficina o no tenía sesiones vivas.
    /// </summary>
    public static async Task<int> CutUserAsync(
        Guid userId,
        Guid tenantId,
        IUserRepository users,
        SessionAccessCutoff cutoff,
        IMessageBus bus,
        DateTime nowUtc,
        string correlationId,
        CancellationToken ct
    )
    {
        var user = await users.GetByIdAsync(userId, ct);
        if (user is null || user.TenantId != tenantId)
            return 0;

        var revoked = await cutoff.ForUserAsync(user, CutoffReason, ct);
        if (revoked > 0)
            await bus.PublishAsync(
                SessionEndedEvents.ForUser(tenantId, userId, null, CutoffReason, nowUtc, correlationId)
            );
        return revoked;
    }

    /// <summary>Mismo id para la misma concesión: un reintento no repite el aviso a la oficina.</summary>
    public static Guid NoticeEventIdFor(Guid grantId)
    {
        var hash = MD5.HashData([.. grantId.ToByteArray(), .. Encoding.UTF8.GetBytes("office_sessions_revoked")]);
        hash[6] = (byte)((hash[6] & 0x0F) | 0x30);
        hash[8] = (byte)((hash[8] & 0x3F) | 0x80);
        return new Guid(hash);
    }

    internal static Result<PlatformOperatorActionRecordedIntegrationEvent?> Audit(
        PlatformOperatorStamp? stamp,
        EmergencyAccessGrant grant,
        string reason,
        object? after
    ) =>
        AuthOperatorAudit.Build(
            stamp,
            new PlatformOperatorAction(AuditAction, AuditResource, grant.TargetTenantId.ToString())
            {
                TargetTenantId = grant.TargetTenantId,
                Reason = reason,
                TicketId = grant.TicketId,
                After = after,
            }
        );
}

/// <summary>
/// Corta todas las sesiones de una oficina cliente con la concesión de emergencia activa del solicitante para esa
/// oficina (ABAC; se vuelve a leer aquí porque el permiso efectivo tiene caché). Un usuario por transacción con su
/// outbox; después, la auditoría con el conteo y el aviso a la oficina.
/// </summary>
public static class RevokeTenantSessionsHandler
{
    public static async Task<Result<RevokeTenantSessionsResponse>> Handle(
        RevokeTenantSessionsCommand command,
        ITenantRegistry tenants,
        IEmergencyAccessGrantRepository grants,
        ISessionRepository sessions,
        IAuthUnitRunner units,
        ICorrelationContext correlation,
        IMessageBus bus,
        CancellationToken ct
    )
    {
        var reason = PlatformReason.Create(command.Reason);
        if (reason.IsFailure)
            return Fail(reason.Error);

        var office =
            command.TenantId == Guid.Empty || command.TenantId == PlatformTenant.Id
                ? null
                : await tenants.GetByIdAsync(command.TenantId, ct);
        if (command.TenantId == PlatformTenant.Id || office is { Kind: not TenantKind.Customer })
            return Fail(EmergencyGrantErrors.OfficeNotCustomer);
        if (office is null)
            return Fail(EmergencyGrantErrors.OfficeNotFound);

        var now = DateTime.UtcNow;
        var grant = await grants.GetActiveGrantForAsync(command.RequestedByUserId, command.TenantId, now, ct);
        if (
            grant is null
            || grant.Id != command.GrantId
            || grant.Capability != EmergencyAccessCapability.IncidentContainment
        )
            return Fail(EmergencyGrantErrors.ScopeMismatch);

        // Se arma antes de cortar: un sello o un motivo inválidos no dejan sesiones cortadas sin registro.
        var probe = TenantSessionContainment.Audit(command.Operator, grant, reason.Value.Value, null);
        if (probe.IsFailure)
            return Fail(probe.Error);

        var userIds = (await sessions.GetActiveSessionsByTenantAsync(command.TenantId, ct))
            .Select(session => session.UserId)
            .Distinct()
            .ToList();
        var correlationId = correlation.CorrelationId;
        int revoked = 0,
            affected = 0,
            failed = 0;
        foreach (var userId in userIds)
        {
            var cut = 0;
            var outcome = await units.RunAsync(
                command.TenantId,
                async (services, unitBus, token) =>
                {
                    cut = await TenantSessionContainment.CutUserAsync(
                        userId,
                        command.TenantId,
                        services.GetRequiredService<IUserRepository>(),
                        services.GetRequiredService<SessionAccessCutoff>(),
                        unitBus,
                        now,
                        correlationId,
                        token
                    );
                    return cut > 0;
                },
                ct
            );
            if (outcome == AuthUnitOutcome.Committed)
            {
                revoked += cut;
                affected++;
            }
            else if (outcome == AuthUnitOutcome.Failed)
                failed++;
        }

        var record = TenantSessionContainment.Audit(
            command.Operator,
            grant,
            reason.Value.Value,
            new
            {
                grantId = grant.Id,
                usersAffected = affected,
                sessionsRevoked = revoked,
                usersFailed = failed,
            }
        );
        if (record.IsFailure)
            return Fail(record.Error);

        await AuthOperatorAudit.PublishAsync(bus, record.Value);
        await bus.PublishAsync(
            new OfficeSessionsRevokedIntegrationEvent
            {
                EventId = TenantSessionContainment.NoticeEventIdFor(grant.Id),
                TenantId = command.TenantId,
                OccurredOn = now,
                CorrelationId = correlationId,
                GrantId = grant.Id,
                RevokedSessionCount = revoked,
            }
        );
        return Result.Success(new RevokeTenantSessionsResponse(command.TenantId, affected, revoked, failed));
    }

    private static Result<RevokeTenantSessionsResponse> Fail(Error error) =>
        Result.Failure<RevokeTenantSessionsResponse>(error);
}

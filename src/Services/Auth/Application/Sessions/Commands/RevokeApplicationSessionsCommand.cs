using BuildingBlocks.Common;
using BuildingBlocks.Persistence;
using TaxVision.Auth.Application.Abstractions;
using TaxVision.Auth.Application.Common;
using TaxVision.Auth.Domain.ApplicationAccess;
using TaxVision.Auth.Domain.Audit;
using TaxVision.Auth.Domain.Tenants;
using Wolverine;

namespace TaxVision.Auth.Application.Sessions.Commands;

/// <summary>La oficina perdió una aplicación sin gracia: cortar solo las sesiones de esa aplicación (APP-012).</summary>
public sealed record RevokeApplicationSessionsCommand(Guid TenantId, ClientApplication Application);

/// <summary>
/// Retirada selectiva: oficina + canal + actor. Vuelve a mirar el derecho (idempotente: si ya volvió, no corta);
/// solo corta en <c>Enforce</c>; en <c>Measure</c> deja rastro. Guarda y después avisa un SessionEnded por sesión.
/// </summary>
public static class RevokeApplicationSessionsHandler
{
    public static async Task Handle(
        RevokeApplicationSessionsCommand command,
        ApplicationAccessGate access,
        IApplicationAccessQueries queries,
        SessionAccessCutoff cutoff,
        IUnitOfWork unitOfWork,
        IMessageBus bus,
        ICorrelationContext correlation,
        CancellationToken ct
    )
    {
        var mode = await access.ModeAsync(ct);
        if (mode == ApplicationAccessMode.Off || !await StillLostAsync(command, access, ct))
            return;

        var active = await queries.GetActiveSessionsAsync(
            command.TenantId,
            ClientApplicationResolver.SessionScopeOf(command.Application),
            ct
        );
        if (active.Count == 0)
            return;

        if (mode == ApplicationAccessMode.Measure)
        {
            await RecordAsync(command, access, AuthAuditAction.ApplicationAccessWouldDeny, active.Count, ct);
            await unitOfWork.SaveChangesAsync(ct);
            return;
        }

        await cutoff.ForSessionsAsync(active, ApplicationAccessErrors.AccessRemovedReason, ct);
        await RecordAsync(command, access, AuthAuditAction.ApplicationSessionsRevoked, active.Count, ct);
        await unitOfWork.SaveChangesAsync(ct);
        foreach (var session in active)
            await bus.PublishAsync(
                SessionEndedEvents.ForSession(
                    session,
                    ApplicationAccessErrors.AccessRemovedReason,
                    DateTime.UtcNow,
                    correlation.CorrelationId
                )
            );
    }

    private static async Task<bool> StillLostAsync(
        RevokeApplicationSessionsCommand command,
        ApplicationAccessGate access,
        CancellationToken ct
    ) =>
        (await access.AccessForAsync(command.TenantId, ct)).Resolve(command.Application, DateTime.UtcNow).State
        == ApplicationAccessState.NotIncluded;

    private static Task RecordAsync(
        RevokeApplicationSessionsCommand command,
        ApplicationAccessGate access,
        string action,
        int sessions,
        CancellationToken ct
    ) =>
        access.RecordAsync(
            command.TenantId,
            null,
            action,
            $$"""{"application":"{{ClientApplicationCodes.Code(command.Application)}}","point":"application_lost","sessions":{{sessions}}}""",
            ct
        );
}

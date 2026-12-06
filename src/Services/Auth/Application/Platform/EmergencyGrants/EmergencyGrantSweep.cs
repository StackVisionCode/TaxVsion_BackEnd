using BuildingBlocks.Messaging.PlatformIntegrationEvents;
using BuildingBlocks.Persistence;
using TaxVision.Auth.Application.Abstractions;
using TaxVision.Auth.Domain.Platform;
using Wolverine;

namespace TaxVision.Auth.Application.Platform.EmergencyGrants;

/// <summary>
/// Paso del job de caducidad, una concesión por unidad. Lo publicado va por el outbox de la unidad y sale solo si
/// confirma. Devuelve <c>false</c> si no había nada que hacer.
/// </summary>
public static class EmergencyGrantSweep
{
    public static async Task<bool> ExpireAsync(
        Guid grantId,
        DateTime nowUtc,
        IEmergencyAccessGrantRepository grants,
        IUserRepository users,
        IRoleRepository roles,
        IPlatformOwners owners,
        PlatformAuditOptions auditOptions,
        IUnitOfWork unitOfWork,
        IMessageBus bus,
        string correlationId,
        CancellationToken ct
    )
    {
        var grant = await grants.GetAsync(grantId, ct);
        if (grant is null)
            return false;
        var wasActive = grant.Status == EmergencyAccessGrantStatus.Active;
        var before = EmergencyGrantAudit.Snapshot(grant);
        if (grant.Expire(nowUtc).IsFailure)
            return false;

        // Acción del sistema: queda a nombre de quien la pidió, el único operador con acceso.
        var built = PlatformOperatorAudit.BuildFor(
            auditOptions,
            grant.RequesterUserId,
            null,
            AuthOperatorAudit.SourceService,
            new PlatformOperatorAction(EmergencyGrantAudit.Expired, EmergencyGrantAudit.Resource, grant.Id.ToString())
            {
                TargetTenantId = grant.TargetTenantId,
                Reason = wasActive ? EmergencyGrantAudit.ExpiryReason : EmergencyGrantAudit.RequestExpiryReason,
                TicketId = grant.TicketId,
                Before = before,
                After = EmergencyGrantAudit.Snapshot(grant),
                CorrelationId = correlationId,
            }
        );
        // Motivo fijo y foto sin datos sensibles: un fallo aquí es un error de programación.
        var record = built.IsSuccess ? built.Value : throw new InvalidOperationException(built.Error.Message);

        // Una solicitud que nunca se aprobó no cambió permisos: solo la auditoría.
        var requester = wasActive ? await users.GetByIdAsync(grant.RequesterUserId, ct) : null;
        if (requester is null)
        {
            await unitOfWork.SaveChangesAsync(ct);
            await AuthOperatorAudit.PublishAsync(bus, record);
            return true;
        }

        await EmergencyGrantChanges.SaveAndPublishAsync(
            grant,
            requester,
            record,
            roles,
            grants,
            owners,
            unitOfWork,
            bus,
            correlationId,
            ct
        );
        return true;
    }
}

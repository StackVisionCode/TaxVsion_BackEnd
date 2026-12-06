using BuildingBlocks.Common;
using BuildingBlocks.Messaging;
using BuildingBlocks.Messaging.AuthIntegrationEvents;
using BuildingBlocks.Persistence;
using BuildingBlocks.Platform;
using BuildingBlocks.Tenancy;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using TaxVision.Auth.Application.Abstractions;
using TaxVision.Auth.Application.TenantDomains;
using TaxVision.Auth.Domain.Invitations;
using TaxVision.Auth.Domain.TenantDomains;
using TaxVision.Auth.Domain.Users;
using Wolverine;

namespace TaxVision.Auth.Application.Tenants.IntegrationEvents;

public static class TenantCreatedConsumer
{
    public static async Task Handle(
        TenantCreatedIntegrationEvent evt,
        ITenantRegistry tenants,
        IInvitationRepository invitations,
        IRoleRepository roles,
        IMfaRepository mfa,
        ITenantDomainRepository domains,
        ITenantSubdomainReservationRepository reservations,
        IPlatformSettings platform,
        ITokenReferenceStore tokenReferences,
        IAccountTokenProtector tokenProtector,
        IUnitOfWork unitOfWork,
        IMessageBus bus,
        ICorrelationContext correlation,
        ILogger<TenantCreatedIntegrationEvent> logger,
        CancellationToken ct
    )
    {
        var correlationId = string.IsNullOrWhiteSpace(evt.CorrelationId)
            ? evt.EventId.ToString("N")
            : evt.CorrelationId;

        using (correlation.Push(correlationId))
        {
            var kind = Enum.TryParse<TenantKind>(evt.Kind, true, out var parsedKind) ? parsedKind : TenantKind.Customer;

            await tenants.UpsertCreatedAsync(evt.NewTenantId, evt.Name, evt.SubDomain, kind, evt.DefaultTimeZoneId, ct);

            InvitationCreatedIntegrationEvent? adminInvitation = null;

            if (kind == TenantKind.Customer)
            {
                // Roles de sistema y política MFA por defecto (idempotente). En el alta pagada los roles los siembra
                // solo el paso que crea al dueño, antes de crearlo: sembrarlos también aquí chocaba con él.
                if (evt.OnboardingId is null)
                    await roles.EnsureSystemRolesAsync(evt.NewTenantId, ct);
                if (await mfa.GetPolicyAsync(evt.NewTenantId, ct) is null)
                {
                    await mfa.AddPolicyAsync(Domain.Mfa.TenantMfaPolicy.CreateDefault(evt.NewTenantId), ct);
                }

                await EnsurePrimaryDomainAsync(evt, domains, reservations, platform.Current.BaseDomain, logger, ct);

                // PayFlow (Fase 16) — un tenant creado vía onboarding pago-primero ya tiene su
                // TenantAdmin creado directo por la Saga (CreateTenantOwnerFromOnboardingCommand),
                // no por invitación: crear una Invitation acá sería redundante (y el AdminEmail/
                // AdminInvitationTokenHash de ese evento son placeholders vacíos, ver
                // CreateTenantFromOnboardingHandler en Tenant).
                if (evt.OnboardingId is null)
                {
                    var existing = await invitations.GetByTokenHashAsync(evt.AdminInvitationTokenHash, ct);
                    if (existing is null)
                    {
                        var expiresAtUtc = evt.AdminInvitationExpiresAtUtc ?? DateTime.UtcNow.AddDays(7);

                        if (expiresAtUtc <= DateTime.UtcNow)
                        {
                            await unitOfWork.SaveChangesAsync(ct);
                            return;
                        }

                        var invitationResult = Invitation.Create(
                            evt.NewTenantId,
                            evt.AdminEmail,
                            UserActorType.TenantAdmin,
                            customerId: null,
                            invitedByUserId: null,
                            tokenHash: evt.AdminInvitationTokenHash,
                            expiresAtUtc: expiresAtUtc
                        );
                        if (invitationResult.IsFailure)
                            throw new InvalidOperationException(invitationResult.Error.Message);

                        var rawToken = evt.AdminInvitationTokenReference is { } reference
                            ? await tokenReferences.ConsumeAsync(reference, ct)
                            : null;

                        if (!string.IsNullOrWhiteSpace(rawToken))
                        {
                            invitationResult.Value.MarkSent();
                            var tokenFields = tokenProtector.Seal(
                                AuthTokenPayloadSchemas.Invitation,
                                AuthTokenPayloadSchemas.InvitationBinding(evt.NewTenantId, invitationResult.Value.Id),
                                rawToken
                            );
                            adminInvitation = new InvitationCreatedIntegrationEvent
                            {
                                TenantId = evt.NewTenantId,
                                InvitationId = invitationResult.Value.Id,
                                Email = evt.AdminEmail,
                                ActorType = UserActorType.TenantAdmin.ToString(),
                                RawToken = tokenFields.RawToken,
                                ProtectedToken = tokenFields.ProtectedToken,
                                ExpiresAtUtc = expiresAtUtc,
                                TenantName = evt.Name,
                                TenantSubdomain = evt.SubDomain,
                                InviterName = platform.Current.BrandName,
                                CorrelationId = correlationId,
                            };
                        }

                        await invitations.AddAsync(invitationResult.Value, ct);
                    }
                }
            }

            await unitOfWork.SaveChangesAsync(ct);
            if (adminInvitation is not null)
                await bus.PublishAsync(adminInvitation);
        }
    }

    /// <summary>
    /// Crea el TenantDomain primario (subdominio.baseDomain) para el tenant, idempotente.
    /// No lanza si el slug del subdominio no es válido bajo las reglas de Auth (ej. quedó
    /// reservado o cambió de formato) — eso no debe bloquear el alta del resto del tenant
    /// (roles/MFA/invitación); solo se registra para remediación manual (Fase A5/admin).
    /// </summary>
    private static async Task EnsurePrimaryDomainAsync(
        TenantCreatedIntegrationEvent evt,
        ITenantDomainRepository domains,
        ITenantSubdomainReservationRepository reservations,
        string baseDomain,
        ILogger logger,
        CancellationToken ct
    )
    {
        var existingDomains = await domains.GetByTenantAsync(evt.NewTenantId, ct);
        if (existingDomains.Any(domain => domain.IsPrimary))
            return;

        var slugResult = SubdomainSlug.FromAccepted(evt.SubDomain);
        if (slugResult.IsFailure)
        {
            logger.LogWarning(
                "Tenant {TenantId} subdomain {SubDomain} is not a valid TenantDomain slug ({Error}); "
                    + "skipping primary TenantDomain creation. Requires manual remediation.",
                evt.NewTenantId,
                evt.SubDomain,
                slugResult.Error.Code
            );
            return;
        }

        if (await domains.HostExistsAsync($"{slugResult.Value.Value}.{baseDomain}", ct))
        {
            logger.LogWarning(
                "Host for tenant {TenantId} subdomain {SubDomain} already claimed by another TenantDomain row; "
                    + "skipping. Requires manual remediation.",
                evt.NewTenantId,
                evt.SubDomain
            );
            return;
        }

        var domainResult = TenantDomain.CreateSubdomain(
            evt.NewTenantId,
            slugResult.Value,
            baseDomain,
            createdByUserId: Guid.Empty,
            DateTime.UtcNow
        );
        if (domainResult.IsFailure)
        {
            logger.LogWarning(
                "Failed to create primary TenantDomain for tenant {TenantId}: {Error}",
                evt.NewTenantId,
                domainResult.Error.Code
            );
            return;
        }

        await domains.AddAsync(domainResult.Value, ct);

        // Cierra el flujo de §11: si el slug seguía reservado (registro completado
        // dentro del TTL), la reserva se consume — no bloquea el alta si ya expiró o
        // si nunca hubo reserva (tenants creados sin pasar por ReserveSubdomain, ej.
        // el backfill de tenants viejos).
        var nowUtc = DateTime.UtcNow;
        if (await reservations.GetActiveBySlugAsync(slugResult.Value.Value, nowUtc, ct) is { } reservation)
            reservation.Consume(nowUtc);
    }
}

using BuildingBlocks.Common;
using BuildingBlocks.Messaging.AuthIntegrationEvents;
using BuildingBlocks.Persistence;
using BuildingBlocks.Results;
using BuildingBlocks.Tenancy;
using Microsoft.Extensions.Options;
using TaxVision.Auth.Application.Abstractions;
using TaxVision.Auth.Domain.TenantDomains;
using Wolverine;

namespace TaxVision.Auth.Application.TenantDomains.Commands;

/// <summary>
/// Fase A7 — bloquea un slug de subdominio para un email mientras el registro de la
/// oficina termina de completarse (ver Auth_y_CloudStorage_Plan_Completitud_v2.md §11,
/// pasos 2-3): el apex llama check-availability, y si el usuario decide seguir con ese
/// slug, llama a este comando antes de enviar el resto del formulario de alta. El
/// servicio Tenant nunca llama a Auth por HTTP para esto — la reserva es solo un gate
/// entre el frontend y Auth; el Tenant nace después, vía TenantCreatedIntegrationEvent,
/// que consume la reserva si sigue vigente (ver TenantCreatedConsumer).
/// </summary>
public sealed record ReserveSubdomainCommand(string? Slug, string? Email);

/// <summary>
/// <paramref name="RegistrationTicket"/> es el JWT que TaxVision.Tenant.Api exige (policy
/// "TenantRegistration") para aceptar el POST de creación de tenant sin requerir un rol
/// PlatformAdmin: prueba que este slug/email fue reservado en Auth, sin que Tenant tenga
/// que llamar de vuelta a Auth por HTTP.
/// </summary>
public sealed record SubdomainReservationResponse(
    string Slug,
    string ReservedByEmail,
    DateTime ExpiresAtUtc,
    string RegistrationTicket
);

public static class ReserveSubdomainHandler
{
    public static async Task<Result<SubdomainReservationResponse>> Handle(
        ReserveSubdomainCommand command,
        ITenantDomainRepository domains,
        ITenantSubdomainReservationRepository reservations,
        IReservedSubdomainEntryRepository reservedNames,
        ISubdomainHoldReader onboardingHolds,
        IOptions<TenantDomainOptions> options,
        IUnitOfWork unitOfWork,
        IMessageBus bus,
        ICorrelationContext correlation,
        IJwtTokenGenerator jwt,
        CancellationToken ct
    )
    {
        var slugResult = SubdomainSlug.Create(command.Slug);
        if (slugResult.IsFailure)
            return Result.Failure<SubdomainReservationResponse>(slugResult.Error);

        var slug = slugResult.Value;
        var nowUtc = DateTime.UtcNow;

        if (await reservedNames.MatchesAsync(slug.Value, ct))
            return Result.Failure<SubdomainReservationResponse>(SubdomainSlug.Reserved);

        if (await domains.SlugExistsAsync(slug.Value, ct))
            return Result.Failure<SubdomainReservationResponse>(
                new Error("TenantDomain.SlugTaken", "This subdomain is already in use.")
            );

        if (await reservations.GetActiveBySlugAsync(slug.Value, nowUtc, ct) is not null)
            return Result.Failure<SubdomainReservationResponse>(
                new Error("TenantDomain.SlugReservedTemporarily", "This subdomain is temporarily reserved.")
            );

        // Auditoría F11 — cruza también contra la reserva de PayFlow (Path C, Fase 14): sin este
        // chequeo, un comprador en pleno onboarding pago-primero podía perder su slug frente a
        // alguien completando el alta directa (Path A) al mismo tiempo, y viceversa.
        if (await onboardingHolds.IsHeldAsync(slug.Value, nowUtc, ct))
            return Result.Failure<SubdomainReservationResponse>(
                new Error("TenantDomain.SlugReservedTemporarily", "This subdomain is temporarily reserved.")
            );

        var reservationResult = TenantSubdomainReservation.Create(
            slug,
            command.Email ?? string.Empty,
            nowUtc,
            TimeSpan.FromMinutes(options.Value.SubdomainReservationTtlMinutes)
        );
        if (reservationResult.IsFailure)
            return Result.Failure<SubdomainReservationResponse>(reservationResult.Error);

        var reservation = reservationResult.Value;
        await reservations.AddAsync(reservation, ct);

        await unitOfWork.SaveChangesAsync(ct);
        await bus.PublishAsync(
            new TenantDomainReservedIntegrationEvent
            {
                TenantId = PlatformTenant.Id,
                CorrelationId = correlation.CorrelationId,
                Slug = reservation.SubdomainSlug,
                ReservedByEmail = reservation.ReservedByEmail,
                ExpiresAtUtc = reservation.ExpiresAtUtc,
            }
        );

        var ticket = jwt.GenerateTenantRegistrationTicket(
            reservation.SubdomainSlug,
            reservation.ReservedByEmail,
            reservation.ExpiresAtUtc
        );

        return Result.Success(
            new SubdomainReservationResponse(
                reservation.SubdomainSlug,
                reservation.ReservedByEmail,
                reservation.ExpiresAtUtc,
                ticket.Token
            )
        );
    }
}

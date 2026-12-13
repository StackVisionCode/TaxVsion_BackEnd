using BuildingBlocks.Common;
using BuildingBlocks.Messaging.AuthIntegrationEvents;
using TaxVision.Auth.Domain.Sessions.Events;

namespace TaxVision.Auth.Application.Sessions.DomainEvents;

/// <summary>
/// F3-03 (SP-26): sesión desde un dispositivo nuevo → alerta de seguridad (correo y campanita al dueño de la cuenta).
/// Wolverine lo despacha después del commit, desde la cola domain-events.
/// </summary>
public static class SignedInFromNewDeviceHandler
{
    public static SecurityAlertIntegrationEvent Handle(SignedInFromNewDevice evt, ICorrelationContext correlation) =>
        new()
        {
            TenantId = evt.TenantId,
            UserId = evt.UserId,
            AlertType = SecurityAlertType.NewDeviceSignIn,
            IpAddress = evt.IpAddress,
            UserAgent = evt.UserAgent,
            CorrelationId = correlation.CorrelationId,
        };
}

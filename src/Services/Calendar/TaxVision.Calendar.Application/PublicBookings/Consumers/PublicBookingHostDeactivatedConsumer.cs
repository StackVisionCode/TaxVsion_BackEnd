using BuildingBlocks.Messaging.AuthIntegrationEvents;
using BuildingBlocks.Tenancy;
using Microsoft.Extensions.Logging;
using TaxVision.Calendar.Domain.PublicBookings;
using Wolverine;

namespace TaxVision.Calendar.Application.PublicBookings.Consumers;

/// <summary>
/// Baja de un operador anfitrión de demos (V2-F1-L11): el mismo traspaso que el retiro. Solo la oficina de
/// plataforma tiene páginas de demos, así que los usuarios de oficinas se ignoran. Reactivar no lo devuelve como
/// anfitrión: se vuelve a agregar en la consola.
/// </summary>
public static class PublicBookingHostDeactivatedConsumer
{
    public static async Task Handle(
        UserDeactivatedIntegrationEvent msg,
        PublicBookingHostHandover handover,
        IMessageBus bus,
        ILogger<PublicBooking> logger,
        CancellationToken ct
    )
    {
        if (msg.TenantId != PlatformTenant.Id)
            return;

        var (moved, cancelled) = await handover.RemoveHostAsync(msg.TenantId, msg.UserId, msg.UserId, bus, ct);

        if (moved + cancelled > 0)
            logger.LogInformation(
                "Deactivated demo host {UserId}: {Moved} public booking(s) handed over, {Cancelled} cancelled.",
                msg.UserId,
                moved,
                cancelled
            );
    }
}

using BuildingBlocks.Messaging.AuthIntegrationEvents;
using Microsoft.Extensions.Logging;
using TaxVision.Calendar.Domain.PublicBookings;
using Wolverine;

namespace TaxVision.Calendar.Application.PublicBookings.Consumers;

/// <summary>
/// Retiro de un anfitrión de demos públicas (guardrail 38). Deja de atender en sus páginas (la que se queda sin
/// anfitriones se apaga) y cada demo futura suya pasa a otro anfitrión libre a la misma hora, con su enlace; si no
/// hay ninguno, queda «para reprogramar» (DV2-07) y el visitante recibe el enlace para elegir otra hora.
/// La cita de una demo no la toca <c>CalendarUserOffboardedConsumer</c>: se cambia siempre desde su reserva.
/// </summary>
public static class PublicBookingHostOffboardedConsumer
{
    public static async Task Handle(
        UserOffboardedIntegrationEvent msg,
        PublicBookingHostHandover handover,
        IMessageBus bus,
        ILogger<PublicBooking> logger,
        CancellationToken ct
    )
    {
        var actor = msg.OffboardedByUserId ?? msg.UserId;
        var (moved, cancelled) = await handover.RemoveHostAsync(msg.TenantId, msg.UserId, actor, bus, ct);

        if (moved + cancelled > 0)
            logger.LogInformation(
                "Offboarded demo host {UserId}: {Moved} public booking(s) handed over, {Cancelled} cancelled, in tenant {TenantId}.",
                msg.UserId,
                moved,
                cancelled,
                msg.TenantId
            );
    }
}

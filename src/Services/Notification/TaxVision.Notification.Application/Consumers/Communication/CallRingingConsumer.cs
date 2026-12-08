using BuildingBlocks.Messaging.CommunicationIntegrationEvents;
using Wolverine.Attributes;

namespace TaxVision.Notification.Application.Consumers.Communication;

/// <summary>
/// Timbre del teléfono con la app cerrada. Los eventos solo pasan el trabajo al carril de llamadas; los envíos corren
/// ahí, sin transacción abierta.
/// </summary>
public static class CallRingingConsumer
{
    // El timbre y el aviso normal son mensajes aparte: si uno falla, el otro sale igual.
    public static (RingCallDevices?, DispatchCallNotice?) Handle(CallStartedIntegrationEvent evt, TimeProvider clock)
    {
        if (
            evt.TenantId == Guid.Empty
            || evt.CalleeUserId == Guid.Empty
            || evt.CalleeUserId == evt.CallerUserId
            || CallRingWindow.Remaining(evt, clock.GetUtcNow().UtcDateTime) <= TimeSpan.Zero
        )
            return (null, null);
        return (new RingCallDevices(evt.TenantId, evt), new DispatchCallNotice(evt.TenantId, evt));
    }

    public static StopCallRinging? Handle(CallAcceptedIntegrationEvent evt) =>
        Stop(evt.TenantId, evt.CallId, evt.CalleeUserId, CallStopReasons.Accepted, evt.AcceptedAtUtc);

    // Colgar una llamada ya contestada no tiene timbre que apagar.
    public static StopCallRinging? Handle(CallEndedIntegrationEvent evt) =>
        evt.EndReason switch
        {
            "Rejected" => Stop(evt.TenantId, evt.CallId, evt.CalleeUserId, CallStopReasons.Rejected, evt.EndedAtUtc),
            "Cancelled" => Stop(evt.TenantId, evt.CallId, evt.CalleeUserId, CallStopReasons.Cancelled, evt.EndedAtUtc),
            _ => null,
        };

    // Una cancelada publica además call.ended, que ya apagó el timbre.
    public static StopCallRinging? Handle(CallMissedIntegrationEvent evt) =>
        evt.Reason == "Cancelled"
            ? null
            : Stop(evt.TenantId, evt.CallId, evt.CalleeUserId, CallStopReasons.Missed, evt.MissedAtUtc);

    // El intento y el resultado se guardan por su cuenta (PushAttemptRecorder).
    [NonTransactional]
    public static Task Handle(RingCallDevices command, CallRinger ringer, CancellationToken ct) =>
        ringer.RingAsync(command.Call, ct);

    [NonTransactional]
    public static Task Handle(StopCallRinging command, CallRinger ringer, CancellationToken ct) =>
        ringer.StopAsync(command, ct);

    private static StopCallRinging? Stop(Guid tenantId, Guid callId, Guid calleeUserId, string reason, DateTime at) =>
        tenantId == Guid.Empty || calleeUserId == Guid.Empty
            ? null
            : new StopCallRinging(tenantId, callId, calleeUserId, reason, at);
}

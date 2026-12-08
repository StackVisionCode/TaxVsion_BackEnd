using BuildingBlocks.Messaging.CommunicationIntegrationEvents;

namespace TaxVision.Notification.Application.Consumers.Communication;

/// <summary>Hace sonar los teléfonos de quien recibe la llamada.</summary>
public sealed record RingCallDevices(Guid TenantId, CallStartedIntegrationEvent Call);

/// <summary>Aviso normal de llamada entrante (navegador y apps sin timbre propio).</summary>
public sealed record DispatchCallNotice(Guid TenantId, CallStartedIntegrationEvent Call);

/// <summary>Apaga el timbre en los Android de quien recibía la llamada.</summary>
public sealed record StopCallRinging(
    Guid TenantId,
    Guid CallId,
    Guid CalleeUserId,
    string Reason,
    DateTime OccurredAtUtc
);

/// <summary>Por qué dejó de sonar; la app lo compara tal cual.</summary>
public static class CallStopReasons
{
    public const string Accepted = "accepted";
    public const string Rejected = "rejected";
    public const string Cancelled = "cancelled";
    public const string Missed = "missed";
}

internal static class CallRingWindow
{
    // Eventos sin RingExpiresAtUtc (versión anterior de Communication).
    private static readonly TimeSpan LegacyDuration = TimeSpan.FromSeconds(45);

    public static DateTime ExpiresAtUtc(CallStartedIntegrationEvent call) =>
        call.RingExpiresAtUtc ?? call.RingingAtUtc + LegacyDuration;

    /// <summary>Segundos enteros que quedan de timbre; cero o menos = ya no suena.</summary>
    public static TimeSpan Remaining(CallStartedIntegrationEvent call, DateTime nowUtc) =>
        TimeSpan.FromSeconds(Math.Ceiling((ExpiresAtUtc(call) - nowUtc).TotalSeconds));
}

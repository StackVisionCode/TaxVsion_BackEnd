using System.Text.Json.Serialization;
using BuildingBlocks.Platform.Ops;

namespace TaxVision.Gateway.PlatformSystem;

[JsonConverter(typeof(JsonStringEnumConverter<ServiceHealthState>))]
public enum ServiceHealthState
{
    Healthy,
    Unhealthy,
    Unreachable,
}

[JsonConverter(typeof(JsonStringEnumConverter<ServiceMessagingState>))]
public enum ServiceMessagingState
{
    Ok,

    /// <summary>El servicio todavía no encendió la pieza (L02) o no es .NET.</summary>
    NotEnabled,

    /// <summary>No respondió, respondió con error o el Gateway no tiene token de servicio.</summary>
    Unavailable,
}

public sealed record ServiceHealth(string Service, ServiceHealthState State, int? HttpStatus, long LatencyMs);

public sealed record SystemHealthResponse(DateTimeOffset CapturedAtUtc, IReadOnlyList<ServiceHealth> Services);

public sealed record SystemJobsResponse(
    DateTimeOffset CapturedAtUtc,
    bool Available,
    IReadOnlyList<JobRunSnapshot> Jobs
);

public sealed record ServiceMessaging(string Service, ServiceMessagingState State, MessagingStatusResponse? Status);

public sealed record SystemMessagingResponse(DateTimeOffset CapturedAtUtc, IReadOnlyList<ServiceMessaging> Services);

/// <summary>Lo que manda la consola para reintentar o descartar: solo el motivo.</summary>
public sealed record DeadLetterActionBody(string? Reason);

using TaxVision.Campaigns.Domain.ChannelControl;

namespace TaxVision.Campaigns.Api.Requests;

/// <summary>
/// PlatformAdmin fija o levanta la restricción del canal. <c>State</c>: <c>TemporarilyThrottled</c>,
/// <c>SuspendedForAbuse</c>, <c>AdministrativelyDisabled</c> o <c>Available</c> (levantar). <c>ReasonCode</c> es
/// obligatorio; <c>ReasonNote</c> es el motivo del operador (obligatorio, 10 a 500); <c>BlockedUntilUtc</c> solo para
/// la temporal (24 h si no viene).
/// </summary>
public sealed record SetChannelControlRequest(
    CampaignChannelState State,
    string? ReasonCode,
    string? ReasonNote = null,
    DateTime? BlockedUntilUtc = null
);

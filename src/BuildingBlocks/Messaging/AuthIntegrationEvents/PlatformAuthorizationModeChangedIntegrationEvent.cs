using Wolverine.Attributes;

namespace BuildingBlocks.Messaging.AuthIntegrationEvents;

/// <summary>
/// Auth cambió el modo del «pasa todo» de PlatformAdmin (DV2-11). <see cref="Version"/> sube en cada cambio: quien lo
/// aplique descarta una versión igual o menor a la que ya tiene. Modos: <c>Legacy</c>, <c>Observe</c>, <c>Enforce</c>.
/// </summary>
[MessageIdentity("auth.platform_authorization_mode.changed.v1")]
public sealed record PlatformAuthorizationModeChangedIntegrationEvent : IntegrationEvent
{
    public required long Version { get; init; }
    public required string GlobalMode { get; init; }

    /// <summary>Servicio → modo. Un servicio ausente sigue el modo global.</summary>
    public IReadOnlyDictionary<string, string> ServiceModes { get; init; } = new Dictionary<string, string>();
}

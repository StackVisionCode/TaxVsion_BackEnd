using BuildingBlocks.Results;

namespace TaxVision.CloudStorage.Domain.Providers;

/// <summary>Errores de las transiciones de <see cref="TenantCloudConnection"/>.</summary>
public static class CloudConnectionErrors
{
    public static readonly Error GraceExpired = new(
        "CloudConnection.GraceExpired",
        "The time to restore this connection is over. Connect it again."
    );

    public static readonly Error GraceNotOver = new(
        "CloudConnection.GraceNotOver",
        "The connection is still inside its grace period."
    );

    public static readonly Error PersonalAccountMustReconnect = new(
        "CloudConnection.PersonalAccountMustReconnect",
        "This connection uses the account of someone who left. Reconnect it with an office account or disconnect it."
    );

    public static Error InvalidTransition(CloudConnectionState from, CloudConnectionState to) =>
        new Error("CloudConnection.InvalidTransition", "The cloud connection cannot change to that state.").WithParams(
            ("from", from.ToString()),
            ("to", to.ToString())
        );

    public static Error InvalidReason(CloudConnectionStateReason reason) =>
        new Error("CloudConnection.InvalidReason", "That reason does not apply to this change.").WithParams(
            ("reason", reason.ToString())
        );
}

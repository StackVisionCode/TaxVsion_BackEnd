using BuildingBlocks.Results;

namespace TaxVision.Auth.Domain.Platform;

public static class PlatformAuthorizationPolicyErrors
{
    public static readonly Error EnforceRequiresOwner = new(
        "Platform.EnforceRequiresOwner",
        "Enforce requires at least one active Platform Owner with MFA."
    );
    public static readonly Error NoChange = new(
        "Platform.AuthorizationModeUnchanged",
        "The authorization mode already has these values."
    );
    public static readonly Error InvalidMode = new(
        "Platform.AuthorizationModeInvalid",
        "The mode must be Legacy, Observe or Enforce."
    );
    public static readonly Error InvalidService = new(
        "Platform.AuthorizationModeInvalidService",
        "Service names must be 1 to 64 letters, digits, dots or dashes."
    );
    public static readonly Error ActorRequired = new(
        "Platform.AuthorizationModeActorRequired",
        "The operator who changes the mode is required."
    );
}

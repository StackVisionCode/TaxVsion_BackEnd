using BuildingBlocks.Results;

namespace TaxVision.Auth.Domain.ApplicationAccess;

/// <summary>Errores del interruptor del acceso por aplicación (<see cref="PlatformApplicationAccessPolicy"/>).</summary>
public static class PlatformApplicationAccessPolicyErrors
{
    public static readonly Error ReasonRequired = new(
        "ApplicationAccessPolicy.ReasonRequired",
        "A reason is required to change the policy."
    );
    public static readonly Error ReasonTooLong = new(
        "ApplicationAccessPolicy.ReasonTooLong",
        "The reason exceeds the maximum length."
    );
    public static readonly Error ActorRequired = new(
        "ApplicationAccessPolicy.ActorRequired",
        "The platform admin who changes the policy is required."
    );
    public static readonly Error NoChange = new(
        "ApplicationAccessPolicy.NoChange",
        "The policy already has this mode."
    );
    public static readonly Error InvalidMode = new(
        "ApplicationAccessPolicy.InvalidMode",
        "The mode must be Off, Measure or Enforce."
    );
}

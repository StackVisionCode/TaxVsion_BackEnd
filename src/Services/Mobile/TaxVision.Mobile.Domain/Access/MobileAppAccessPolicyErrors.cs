using BuildingBlocks.Results;

namespace TaxVision.Mobile.Domain.Access;

/// <summary>Errores de la política de acceso a la app (<see cref="MobileAppAccessPolicy"/>).</summary>
public static class MobileAppAccessPolicyErrors
{
    public static readonly Error ReasonRequired = new(
        "MobileAppAccessPolicy.ReasonRequired",
        "A reason is required to change the policy."
    );
    public static readonly Error ReasonTooLong = new(
        "MobileAppAccessPolicy.ReasonTooLong",
        "The reason exceeds the maximum length."
    );
    public static readonly Error ActorRequired = new(
        "MobileAppAccessPolicy.ActorRequired",
        "The platform admin who changes the policy is required."
    );
    public static readonly Error NoChange = new("MobileAppAccessPolicy.NoChange", "The policy already has this mode.");
}

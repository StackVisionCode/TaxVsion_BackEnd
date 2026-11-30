using BuildingBlocks.Results;

namespace TaxVision.Signature.Domain.Quota;

/// <summary>Errores de la política de la cuota de firmas (<see cref="SignatureQuotaPolicy"/>).</summary>
public static class SignatureQuotaPolicyErrors
{
    public static readonly Error ReasonRequired = new(
        "SignatureQuotaPolicy.ReasonRequired",
        "A reason is required to change the policy."
    );
    public static readonly Error ReasonTooLong = new(
        "SignatureQuotaPolicy.ReasonTooLong",
        "The reason exceeds the maximum length."
    );
    public static readonly Error ActorRequired = new(
        "SignatureQuotaPolicy.ActorRequired",
        "The platform admin who changes the policy is required."
    );
    public static readonly Error NoChange = new("SignatureQuotaPolicy.NoChange", "The policy already has this mode.");
}

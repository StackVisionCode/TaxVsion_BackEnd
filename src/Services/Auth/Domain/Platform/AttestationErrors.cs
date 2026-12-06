using BuildingBlocks.Results;

namespace TaxVision.Auth.Domain.Platform;

public static class AttestationErrors
{
    public static readonly Error TypedNameInvalid = new(
        "Attestation.TypedNameInvalid",
        $"Type your full name ({OperatorAttestation.MinNameLength} to {OperatorAttestation.MaxNameLength} characters)."
    );
    public static readonly Error LocationRequired = new(
        "Attestation.LocationRequired",
        "Declare whether you work from the United States."
    );
    public static readonly Error VersionNotCurrent = new(
        "Attestation.VersionNotCurrent",
        "Only the current published notice can be signed. Reload it and try again."
    );
    public static readonly Error SelfCorrection = new(
        "Attestation.SelfCorrection",
        "Another operator must correct your declared location."
    );
    public static readonly Error NotFound = new("Attestation.NotFound", "The signature was not found.");

    // Concesión de emergencia (V2-F3-L02): firma vigente desde EE. UU.
    public static readonly Error Required = new(
        "Attestation.Required",
        "Sign the current confidentiality notice to continue."
    );
    public static readonly Error OutsideUnitedStates = new(
        "Attestation.OutsideUnitedStates",
        "Emergency access is only available to operators working from the United States."
    );
}

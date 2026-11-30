using BuildingBlocks.Results;
using TaxVision.Auth.Domain.Tenants;

namespace TaxVision.Auth.Application.Common;

/// <summary>Disponibilidad de una oficina en el selector y, si no se puede elegir, el error que la explica.</summary>
public sealed record OfficeApplicationStatus(
    OfficeAvailability Availability,
    string? AlternativeApplication,
    DateTime? GraceEndsAtUtc,
    Error? Denial
)
{
    public static readonly OfficeApplicationStatus Available = new(OfficeAvailability.Available, null, null, null);

    public bool CanSignIn => Availability is OfficeAvailability.Available or OfficeAvailability.Grace;

    public static OfficeApplicationStatus InGrace(DateTime? graceEndsAtUtc) =>
        new(OfficeAvailability.Grace, null, graceEndsAtUtc, null);

    public static OfficeApplicationStatus NotIncluded(ApplicationAccessDecision decision, Error denial) =>
        new(
            OfficeAvailability.ApplicationNotIncluded,
            decision.Alternative is { } alternative ? ClientApplicationCodes.Code(alternative) : null,
            null,
            denial
        );

    public static OfficeApplicationStatus Paused(Error denial) =>
        new(OfficeAvailability.OfficePaused, null, null, denial);
}

using BuildingBlocks.Results;

namespace TaxVision.Mobile.Domain.Access;

/// <summary>La oficina no tiene la app del cliente (o está en gracia y la operación es nueva). 403.</summary>
public static class MobileAppAccessErrors
{
    public const string Code = "Mobile.ApplicationAccessNotIncluded";

    private static readonly Error Base = new(Code, "The mobile app isn't available for your tax office right now.");

    /// <summary><c>state</c> le dice a la app si es un viaje nuevo en gracia o el fin del acceso.</summary>
    public static Error NotIncluded(MobileAppAccessState state) =>
        state.GraceEndsAtUtc is { } graceEnds
            ? Base.WithParams(
                ("application", "client_mobile"),
                ("state", state.Status.ToString()),
                ("graceEndsAtUtc", graceEnds)
            )
            : Base.WithParams(("application", "client_mobile"), ("state", state.Status.ToString()));
}

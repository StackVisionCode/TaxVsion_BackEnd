using BuildingBlocks.Messaging.PlatformIntegrationEvents;
using TaxVision.Mobile.Domain.Trips;

namespace TaxVision.Mobile.Application.Platform.MileageRates;

/// <summary>Registro de auditoría de un cambio del catálogo: qué tasa, antes, después y por qué.</summary>
internal static class StandardRateChange
{
    /// <summary>
    /// Un cambio sin su registro no se guarda: Wolverine guarda el DbContext aunque el handler devuelva un fallo, así que
    /// con la tasa ya cambiada hay que lanzar.
    /// </summary>
    public static PlatformOperatorActionRecordedIntegrationEvent? Audit(
        MileageOperator actor,
        string action,
        StandardMileageRate rate,
        object? before,
        string? reason
    )
    {
        var audit = MobileOperatorAudit.Build(
            actor.Stamp,
            action,
            MobileOperatorAudit.MileageRateResource,
            rate.Id.ToString(),
            before,
            Snapshot(rate),
            reason
        );
        return audit.IsSuccess ? audit.Value : throw new InvalidOperationException(audit.Error.Code);
    }

    public static object Snapshot(StandardMileageRate r) =>
        new
        {
            purpose = r.Purpose,
            effectiveFrom = r.EffectiveFrom.ToString("yyyy-MM-dd"),
            ratePerMile = r.RatePerMile,
            source = r.Source,
            version = r.Version,
            status = r.Status.ToString(),
        };
}

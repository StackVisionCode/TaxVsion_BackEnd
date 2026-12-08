using BuildingBlocks.Messaging.PlatformIntegrationEvents;
using BuildingBlocks.Results;
using TaxVision.Mobile.Application.Trips.Abstractions;
using TaxVision.Mobile.Domain.Trips;

namespace TaxVision.Mobile.Application.Platform.MileageRates;

/// <summary>Lo común de corregir y retirar: elegir las tasas y dejar el registro de auditoría del cambio.</summary>
internal static class StandardRateChange
{
    /// <summary>Las tasas elegidas, todas publicadas y del mismo período.</summary>
    public static async Task<Result<IReadOnlyList<StandardMileageRate>>> SelectAsync(
        IReadOnlyList<Guid>? ids,
        IStandardMileageRates rates,
        CancellationToken ct
    )
    {
        var wanted = ids?.Distinct().ToArray() ?? [];
        if (wanted.Length is 0 or > 10)
            return Result.Failure<IReadOnlyList<StandardMileageRate>>(StandardMileageRateErrors.InvalidSelection);
        var found = await rates.FindAsync(wanted, ct);
        if (found.Count != wanted.Length)
            return Result.Failure<IReadOnlyList<StandardMileageRate>>(StandardMileageRateErrors.NotFound);
        if (found.Any(r => r.Status != StandardMileageRateStatus.Published))
            return Result.Failure<IReadOnlyList<StandardMileageRate>>(StandardMileageRateErrors.NotPublished);
        return found.DistinctBy(r => r.EffectiveFrom).Count() > 1
            ? Result.Failure<IReadOnlyList<StandardMileageRate>>(StandardMileageRateErrors.InvalidSelection)
            : Result.Success(found);
    }

    /// <summary>
    /// Un cambio sin su registro no se guarda: Wolverine guarda el DbContext aunque el handler devuelva un fallo, así que
    /// con la tasa ya cambiada hay que lanzar.
    /// </summary>
    public static PlatformOperatorActionRecordedIntegrationEvent? Audit(
        MileageOperator actor,
        string action,
        object? before,
        IReadOnlyList<StandardMileageRate> after,
        string? reason
    )
    {
        var audit = MobileOperatorAudit.Build(
            actor.Stamp,
            action,
            MobileOperatorAudit.MileageRateResource,
            after[0].EffectiveFrom.ToString("yyyy-MM-dd"),
            before,
            after.Select(Snapshot).ToArray(),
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

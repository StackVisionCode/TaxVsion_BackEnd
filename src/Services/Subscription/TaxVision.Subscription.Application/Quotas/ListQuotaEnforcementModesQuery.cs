using TaxVision.Subscription.Domain.Quotas;

namespace TaxVision.Subscription.Application.Quotas;

/// <summary>PlatformAdmin: modo de cada cupo vendible tal como lo publicó su servicio.</summary>
public sealed record ListQuotaEnforcementModesQuery;

/// <summary>Una clave, su servicio, su modo y cuándo cambió y llegó.</summary>
public sealed record QuotaEnforcementModeResponse(
    string Key,
    string OwnerContext,
    string Mode,
    DateTime ChangedAtUtc,
    DateTime ReceivedAtUtc
);

public static class ListQuotaEnforcementModesHandler
{
    public static async Task<IReadOnlyList<QuotaEnforcementModeResponse>> Handle(
        ListQuotaEnforcementModesQuery query,
        IQuotaEnforcementModeRepository repository,
        CancellationToken ct
    ) =>
        (await repository.ListAsync(ct))
            .OrderBy(projection => projection.Key, StringComparer.Ordinal)
            .Select(projection => new QuotaEnforcementModeResponse(
                projection.Key,
                projection.OwnerContext,
                projection.Mode.ToString(),
                projection.ChangedAtUtc,
                projection.ReceivedAtUtc
            ))
            .ToList();

    /// <summary>Modo vigente de cada clave; la que falta se trata como no confirmada.</summary>
    public static async Task<IReadOnlyDictionary<string, QuotaEnforcementState>> ModesByKeyAsync(
        IQuotaEnforcementModeRepository repository,
        CancellationToken ct
    ) =>
        (await repository.ListAsync(ct)).ToDictionary(
            projection => projection.Key,
            projection => projection.Mode,
            StringComparer.Ordinal
        );
}

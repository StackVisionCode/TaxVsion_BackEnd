using BuildingBlocks.Results;
using TaxVision.Notification.Application.Abstractions;
using TaxVision.Notification.Domain.Notifications;

namespace TaxVision.Notification.Application.Campaigns.Reachability;

/// <summary>Clientes de UNA oficina (la del token de servicio) para la vista previa de una campaña.</summary>
public sealed record GetCampaignReachabilityQuery(
    Guid TenantId,
    IReadOnlyList<Guid> CustomerIds,
    string? Purpose,
    int? DeviceMaxIdleDays
);

/// <summary>
/// PD1: por cliente, si Push e In-App le llegarían y, si no, por qué. Lotes de hasta 500 con una sola lectura; los
/// dispositivos cuentan solo dentro de la ventana de frescura de la política (30 días si no viene).
/// </summary>
public static class GetCampaignReachabilityHandler
{
    public const int MaxCustomers = 500;
    private const int DefaultDeviceMaxIdleDays = 30;
    private const int MaxDeviceMaxIdleDays = 90;

    public static Error TooManyCustomers { get; } =
        new Error(
            "Notification.Reachability.TooManyCustomers",
            $"Ask for at most {MaxCustomers} clients at a time."
        ).WithParams(("max", MaxCustomers));

    public static async Task<Result<CampaignReachabilityResponse>> Handle(
        GetCampaignReachabilityQuery query,
        ICampaignReachabilityReader reader,
        ITenantAppAccess appAccess,
        TimeProvider clock,
        CancellationToken ct
    )
    {
        var customerIds = (query.CustomerIds ?? []).Where(id => id != Guid.Empty).Distinct().ToList();
        if (customerIds.Count > MaxCustomers)
            return Result.Failure<CampaignReachabilityResponse>(TooManyCustomers);
        if (customerIds.Count == 0)
            return Result.Success(new CampaignReachabilityResponse([]));

        var category = CampaignReachabilityRules.CategoryOf(query.Purpose);
        var access = await AccessOfAsync(query.TenantId, appAccess, ct);
        var seenSince = clock.GetUtcNow().UtcDateTime - TimeSpan.FromDays(FreshnessDays(query.DeviceMaxIdleDays));
        var facts = await reader.ReadAsync(query.TenantId, customerIds, category, seenSince, ct);
        var byCustomer = facts.ToDictionary(f => f.CustomerId);

        return Result.Success(
            new CampaignReachabilityResponse(
                customerIds
                    .Select(id =>
                        CampaignReachabilityRules.Evaluate(id, byCustomer.GetValueOrDefault(id), category, access)
                    )
                    .ToList()
            )
        );
    }

    private static async Task<OfficeAppAccess> AccessOfAsync(
        Guid tenantId,
        ITenantAppAccess appAccess,
        CancellationToken ct
    ) =>
        new(
            await appAccess.HasAccessAsync(tenantId, PushPlatformAccess.ClientPortal, ct),
            await appAccess.HasAccessAsync(tenantId, PushPlatformAccess.ClientMobile, ct)
        );

    // Fuera de rango vale lo de siempre: la política ya valida 1–90 días.
    private static int FreshnessDays(int? days) =>
        days is >= 1 and <= MaxDeviceMaxIdleDays ? days.Value : DefaultDeviceMaxIdleDays;
}

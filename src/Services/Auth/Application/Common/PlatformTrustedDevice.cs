using BuildingBlocks.Tenancy;
using TaxVision.Auth.Domain.Mfa;

namespace TaxVision.Auth.Application.Common;

/// <summary>
/// "Recordar dispositivo" de los operadores: como mucho una semana, aunque la política diga más.
/// Se mide desde que se creó, así también se acortan los dispositivos marcados antes de este tope.
/// </summary>
public static class PlatformTrustedDevice
{
    public const int MaxDays = 7;

    public static int DaysFor(Guid tenantId, int policyDays) =>
        tenantId == PlatformTenant.Id ? Math.Min(policyDays, MaxDays) : policyDays;

    public static bool StillTrusted(TrustedDevice? device, Guid userId, Guid tenantId, DateTime now) =>
        device is { IsActive: true }
        && device.UserId == userId
        && (tenantId != PlatformTenant.Id || device.CreatedAtUtc > now.AddDays(-MaxDays));
}

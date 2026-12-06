using BuildingBlocks.Results;
using TaxVision.Tenant.Application.Profiles;
using TaxVision.Tenant.Application.Profiles.Abstractions;

namespace TaxVision.Tenant.Application.Tenants.Platform;

/// <summary>
/// Cabecera de la ficha de una oficina en la consola (V2-F5-L04). Solo metadatos de la oficina: ninguna sección trae
/// datos de sus clientes.
/// </summary>
public sealed record PlatformTenantDetail(
    Guid Id,
    string Name,
    string Subdomain,
    string Status,
    bool IsActive,
    string? CommercialStatus,
    string? PlanCode,
    bool BillingHeld,
    DateTime? BillingHeldAtUtc,
    DateTime CreatedAtUtc,
    DateTime UpdatedAtUtc,
    string DefaultTimeZoneId,
    long Version,
    TenantStatusChangeResponse? LastStatusChange,
    PlatformTenantRetention? Retention = null
);

/// <summary>Calendario de retención de una oficina cerrada (V2-F5-L09); null si no está cerrada.</summary>
public sealed record PlatformTenantRetention(
    DateTime? ClosedAtUtc,
    DateTime? ExportWindowEndsAtUtc,
    DateTime? PurgeScheduledAtUtc,
    DateTime? PurgeRequestedAtUtc,
    string? PurgeHoldReason
);

public sealed record GetPlatformTenantQuery(Guid TenantId);

public static class GetPlatformTenantHandler
{
    public static async Task<Result<PlatformTenantDetail>> Handle(
        GetPlatformTenantQuery query,
        IPlatformTenantReader reader,
        CancellationToken ct
    )
    {
        var detail = await reader.GetDetailAsync(query.TenantId, ct);
        return detail is null
            ? Result.Failure<PlatformTenantDetail>(PlatformTenantErrors.NotFound)
            : Result.Success(detail);
    }
}

/// <summary>Perfil de la oficina para la consola, con el EIN de la oficina enmascarado.</summary>
public sealed record GetPlatformTenantProfileQuery(Guid TenantId);

public static class GetPlatformTenantProfileHandler
{
    public static async Task<Result<OfficeProfileResponse>> Handle(
        GetPlatformTenantProfileQuery query,
        IPlatformTenantReader reader,
        IOfficeProfileRepository profiles,
        CancellationToken ct
    )
    {
        if (!await reader.ExistsAsync(query.TenantId, ct))
            return Result.Failure<OfficeProfileResponse>(PlatformTenantErrors.NotFound);

        var profile = OfficeProfileResponses.From(await profiles.GetAsync(query.TenantId, ct));
        return Result.Success(profile with { Ein = MaskEin(profile.Ein) });
    }

    // Solo los 4 últimos dígitos, como en el resto de la consola.
    internal static string? MaskEin(string? ein)
    {
        if (string.IsNullOrWhiteSpace(ein))
            return null;
        var digits = new string(ein.Where(char.IsDigit).ToArray());
        return digits.Length < 4 ? "**-*******" : $"**-***{digits[^4..]}";
    }
}

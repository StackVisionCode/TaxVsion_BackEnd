namespace TaxVision.Tenant.Application.Platform;

/// <summary>
/// Dominio vigente de la plataforma para quien solo tiene <c>platform.settings.domain.manage</c>: dominio base, host
/// de la API y los hosts derivados. Sin marca ni correos.
/// </summary>
public sealed record PlatformDomainSettingsResponse(
    long Version,
    string BaseDomain,
    string ApiHost,
    string AppHost,
    string ClientHost,
    DateTime UpdatedAtUtc
)
{
    public static PlatformDomainSettingsResponse From(PlatformSettingsResponse settings) =>
        new(
            settings.Version,
            settings.BaseDomain,
            settings.ApiHost,
            settings.AppHost,
            settings.ClientHost,
            settings.UpdatedAtUtc
        );
}

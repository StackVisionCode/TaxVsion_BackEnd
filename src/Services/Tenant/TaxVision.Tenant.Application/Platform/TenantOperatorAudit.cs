using BuildingBlocks.Messaging.PlatformIntegrationEvents;
using BuildingBlocks.Results;
using Wolverine;

namespace TaxVision.Tenant.Application.Platform;

/// <summary>
/// V2-F2-L04: acciones de operador que Tenant registra en la auditoría de plataforma. Solo con el sello del comando
/// (lo pone la Api para un PlatformAdmin con la auditoría encendida); se publica después de guardar.
/// </summary>
public static class TenantOperatorAudit
{
    public const string SourceService = "Tenant";

    public const string TenantCreated = "tenant.created";
    public const string StatusChanged = "tenant.status_changed";
    public const string Closed = "tenant.closed";
    public const string PurgePostponed = "tenant.purge_postponed";
    public const string DirectoryExported = "tenant.directory_exported";

    // PC-15: lectura sensible del perfil de una oficina desde la consola.
    public const string ProfileViewed = "tenant.profile_viewed";
    public const string StatusRepublished = "tenant.status_republished";
    public const string AllStatusRepublished = "tenant.status_republished_all";
    public const string ProfilesImported = "tenant.office_profiles_imported";
    public const string ProfilesRepublished = "tenant.office_profiles_republished";
    public const string LogosRepublished = "tenant.logos_republished";
    public const string SettingsUpdated = "platform.settings_updated";
    public const string DomainChanged = "platform.settings_domain_changed";
    public const string BrandColorsUpdated = "platform.brand.colors_updated";
    public const string BrandAssetUploaded = "platform.brand.asset_uploaded";
    public const string BrandAssetRemoved = "platform.brand.asset_removed";
    public const string BrandSurfaceReset = "platform.brand.surface_reset";
    public const string BrandColorsReset = "platform.brand.colors_reset";
    public const string EmailBrandingUpdated = "tenant.email_branding_updated";
    public const string EmailBrandingReset = "tenant.email_branding_reset";

    public static Result<PlatformOperatorActionRecordedIntegrationEvent?> Build(
        PlatformOperatorStamp? stamp,
        PlatformOperatorAction action
    ) => PlatformOperatorAudit.BuildFor(stamp, SourceService, action);

    public static async Task PublishAsync(IMessageBus bus, PlatformOperatorActionRecordedIntegrationEvent? record)
    {
        if (record is not null)
            await bus.PublishAsync(record);
    }
}

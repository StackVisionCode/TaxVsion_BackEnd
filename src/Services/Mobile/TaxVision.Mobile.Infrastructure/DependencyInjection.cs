using BuildingBlocks.ActorTypeAuthorization;
using BuildingBlocks.CustomerVisibility;
using BuildingBlocks.Imaging;
using BuildingBlocks.Infrastructure.Hosting;
using BuildingBlocks.Infrastructure.RateLimiting;
using BuildingBlocks.Infrastructure.Security;
using BuildingBlocks.Permissions;
using BuildingBlocks.Persistence;
using BuildingBlocks.RateLimiting;
using BuildingBlocks.TenantTimeZones;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using TaxVision.Mobile.Application.Access;
using TaxVision.Mobile.Application.Access.Policy;
using TaxVision.Mobile.Application.Platform.MileageRates;
using TaxVision.Mobile.Application.Projections.Abstractions;
using TaxVision.Mobile.Application.RateLimiting;
using TaxVision.Mobile.Application.RateLimiting.Abstractions;
using TaxVision.Mobile.Application.Staff;
using TaxVision.Mobile.Application.Trips.Abstractions;
using TaxVision.Mobile.Application.Vehicles;
using TaxVision.Mobile.Application.Vehicles.Abstractions;
using TaxVision.Mobile.Infrastructure.Access;
using TaxVision.Mobile.Infrastructure.CloudStorage;
using TaxVision.Mobile.Infrastructure.Permissions;
using TaxVision.Mobile.Infrastructure.Persistence;
using TaxVision.Mobile.Infrastructure.Persistence.Repositories;
using TaxVision.Mobile.Infrastructure.Photos;
using TaxVision.Mobile.Infrastructure.RateLimiting;
using TaxVision.Mobile.Infrastructure.Retention;
using TaxVision.Mobile.Infrastructure.Scheduling;
using TaxVision.Mobile.Infrastructure.Staff;
using TaxVision.Mobile.Infrastructure.Upstream;

namespace TaxVision.Mobile.Infrastructure;

public static class DependencyInjection
{
    public static IServiceCollection AddMobileInfrastructure(
        this IServiceCollection services,
        IConfiguration configuration
    )
    {
        var connection =
            configuration.GetConnectionString("Default")
            ?? throw new InvalidOperationException("Connection string 'Default' is missing.");
        services.AddDbContext<MobileDbContext>(options => options.UseSqlServer(connection));
        services.AddScoped<IUnitOfWork>(sp => sp.GetRequiredService<MobileDbContext>());
        services.AddSingleton(TimeProvider.System);
        services.AddScoped<IVehicleRepository, VehicleRepository>();
        services.AddScoped<ITripRepository, TripRepository>();
        services.AddScoped<IStandardMileageRates, StandardMileageRates>();
        services.AddScoped<IMileagePolicyRepository, MileagePolicyRepository>();
        services.AddScoped<ITripDeductionRecalculation, TripDeductionRecalculation>();
        // V2-F5-L11: participante de la purga de oficinas cerradas.
        services.AddScoped<
            BuildingBlocks.Messaging.TenantIntegrationEvents.ITenantPurgeParticipant,
            Purge.MobileTenantPurgeParticipant
        >();
        AddGpsRetention(services, configuration);
        services.AddScoped<MobileProjectionRepository>();
        services.AddScoped<IMobileProjectionRepository>(sp => sp.GetRequiredService<MobileProjectionRepository>());
        services.AddScoped<IUserPermissionsProjectionReader>(sp => sp.GetRequiredService<MobileProjectionRepository>());
        services.AddScoped<IUserPermissionsProjectionWriter>(sp => sp.GetRequiredService<MobileProjectionRepository>());
        void ConfigureAuth(HttpClient http)
        {
            http.BaseAddress = new Uri(configuration["ServiceAuthClient:AuthBaseUrl"] ?? "http://localhost:5124/");
            http.Timeout = TimeSpan.FromSeconds(15);
        }
        services
            .AddHttpClient<IServiceTokenAcquirer, MobileServiceTokenAcquirer>(ConfigureAuth)
            .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false });
        services
            .AddHttpClient<IPermissionsSnapshotClient, MobilePermissionsSnapshotClient>(ConfigureAuth)
            .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false });
        services.AddTenantTimeZoneProjection<MobileDbContext>();
        services.AddTenantTimeZoneReconciliation<MobileTenantTimeZoneTokenProvider>(configuration);
        AddTenantPlan(services, configuration);
        AddStaffMileage(services, configuration);
        AddApplicationAccess(services);
        AddVehiclePhotos(services, configuration);
        return services;
    }

    // Foto del vehículo: normalizador sin recorte, entrega y URL por M2M a CloudStorage, y barrido de pendientes.
    private static void AddVehiclePhotos(IServiceCollection services, IConfiguration configuration)
    {
        services.AddOptions<VehiclePhotoOptions>().Bind(configuration.GetSection(VehiclePhotoOptions.SectionName));
        services.AddBoundedImageNormalizer();
        var cloudStorage =
            configuration.GetSection(MobileCloudStorageOptions.SectionName).Get<MobileCloudStorageOptions>()
            ?? new MobileCloudStorageOptions();
        void ConfigureCloudStorage(HttpClient http)
        {
            http.BaseAddress = new Uri(cloudStorage.BaseUrl);
            http.Timeout = TimeSpan.FromSeconds(15);
        }
        services
            .AddHttpClient<IVehiclePhotoStorage, CloudStorageVehiclePhotoStorage>(ConfigureCloudStorage)
            .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false });
        services
            .AddHttpClient<IVehiclePhotoUrlClient, CloudStorageVehiclePhotoUrlClient>(ConfigureCloudStorage)
            .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false });
        services.AddScoped<VehiclePhotoPendingSweeper>();
        // V2-F8-L12: lecturas de operación para plataforma.
        services.AddScoped<
            TaxVision.Mobile.Application.Platform.IMobilePlatformOperationsReader,
            Platform.MobilePlatformOperationsReader
        >();
        services.TryAddSingleton<IDistributedLockFactory, RedisDistributedLockFactory>();
        services.AddHostedService<VehiclePhotoPendingSweepJob>();
    }

    // Lecturas del personal: clientes asignados (proyección + reconciliación contra Customer) y lector.
    private static void AddStaffMileage(IServiceCollection services, IConfiguration configuration)
    {
        services.AddCustomerVisibilityProjection<MobileDbContext>();
        services.AddCustomerVisibilityReconciliation<MobilePlatformTokenProvider>(configuration);
        // Si la sección propia no trae la URL de Customer, se reusa Services:Customer:BaseUrl (como FinancialInsights).
        var customerUrl = configuration["Services:Customer:BaseUrl"];
        if (
            string.IsNullOrWhiteSpace(
                configuration[$"{CustomerVisibilityReconciliationOptions.SectionName}:CustomerBaseUrl"]
            ) && !string.IsNullOrWhiteSpace(customerUrl)
        )
            services.PostConfigure<CustomerVisibilityReconciliationOptions>(o => o.CustomerBaseUrl = customerUrl);
        services.AddScoped<IStaffMileageReader, StaffMileageReader>();
        services.AddScoped<IStaffCustomerAssignments, StaffCustomerAssignments>();
    }

    // Acceso a la app del cliente: proyección por oficina, interruptor de plataforma con caché y puerta.
    private static void AddApplicationAccess(IServiceCollection services)
    {
        services.AddMemoryCache();
        services.AddScoped<IMobileAppAccessRepository, MobileAppAccessRepository>();
        services.AddScoped<IMobileAppAccessPolicyRepository, MobileAppAccessPolicyRepository>();
        services.AddScoped<IMobileAppAccessModeReader, CachedMobileAppAccessModeReader>();
        services.AddScoped<IApplicationAccessModeSource, MobileApplicationAccessModeSource>();
        services.AddScoped<MobileAppAccessGate>();
        // Como los demás servicios: el modo vigente se anuncia a Subscription al arrancar.
        services.AddQuotaModeAnnouncer<MobileQuotaModeSource>();
    }

    // Purga del recorrido GPS: opciones, lock entre réplicas y job. Igual en todos los entornos.
    private static void AddGpsRetention(IServiceCollection services, IConfiguration configuration)
    {
        services
            .AddOptions<MileageGpsRetentionOptions>()
            .Bind(configuration.GetSection(MileageGpsRetentionOptions.SectionName))
            .Validate(o => o.IsValid(), "Mobile:GpsRetention has out-of-range values.")
            .ValidateOnStart();
        services.TryAddSingleton<IDistributedLockFactory, RedisDistributedLockFactory>();
        services.AddHostedService<MileageGpsRetentionJob>();
    }

    // Plan del tenant para el gate de mileage: proyección por evento + caché + reparación por pull.
    private static void AddTenantPlan(IServiceCollection services, IConfiguration configuration)
    {
        services.AddScoped<ITenantPlanCodeProjectionRepository, TenantPlanCodeProjectionRepository>();
        services.AddScoped<EfTenantPlanCodeReader>();
        services.AddCachedTenantEntitlementModulesReader<EfTenantEntitlementModulesReader>();
        services.AddScoped(sp => new CachedTenantPlanCodeReader(
            sp.GetRequiredService<BuildingBlocks.Caching.ICacheService>(),
            sp.GetRequiredService<EfTenantPlanCodeReader>()
        ));
        services.AddScoped<ITenantPlanCodeCacheInvalidator, TenantPlanCodeCacheInvalidator>();

        services.AddScoped<TenantEntitlementsResolver>();
        services.AddScoped<TenantEntitlementsRefreshTargets>();
        services
            .AddHttpClient<ITenantEntitlementsSnapshotClient, SubscriptionEntitlementsSnapshotClient>(http =>
            {
                http.BaseAddress = new Uri(configuration["SubscriptionClient:BaseUrl"] ?? "http://localhost:5360/");
                http.Timeout = TimeSpan.FromSeconds(10);
            })
            .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false });
        services
            .AddOptions<TenantEntitlementsReconciliationOptions>()
            .Bind(configuration.GetSection(TenantEntitlementsReconciliationOptions.SectionName));
        services.AddHostedService<TenantEntitlementsReconciliationJob>();
    }
}

using BuildingBlocks.CustomerVisibility;
using BuildingBlocks.Infrastructure.RateLimiting;
using BuildingBlocks.Persistence;
using BuildingBlocks.TenantTimeZones;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using TaxVision.Billing.Application.Abstractions;
using TaxVision.Billing.Application.RateLimiting.Abstractions;
using TaxVision.Billing.Infrastructure.Documents;
using TaxVision.Billing.Infrastructure.Inventory;
using TaxVision.Billing.Infrastructure.Observability;
using TaxVision.Billing.Infrastructure.Payments;
using TaxVision.Billing.Infrastructure.Permissions;
using TaxVision.Billing.Infrastructure.Persistence;
using TaxVision.Billing.Infrastructure.Persistence.Repositories;
using TaxVision.Billing.Infrastructure.RateLimiting;
using TaxVision.Billing.Infrastructure.Reconciliation;
using TaxVision.Billing.Infrastructure.Scheduling;
using TaxVision.Billing.Infrastructure.ServiceAuth;

namespace TaxVision.Billing.Infrastructure;

public static class DependencyInjection
{
    public static IServiceCollection AddBillingInfrastructure(
        this IServiceCollection services,
        IConfiguration configuration
    )
    {
        var connectionString =
            configuration.GetConnectionString("Default")
            ?? throw new InvalidOperationException("Connection string 'Default' is missing.");

        services.AddDbContext<BillingDbContext>(options => options.UseSqlServer(connectionString));
        services.AddScoped<IUnitOfWork>(provider => provider.GetRequiredService<BillingDbContext>());

        // V2-F5-L11: participante de la purga de oficinas.
        services.AddScoped<
            BuildingBlocks.Messaging.TenantIntegrationEvents.ITenantPurgeParticipant,
            Persistence.Purge.BillingTenantPurgeParticipant
        >();
        // PB-07: participante del borrado de un cliente.
        services.AddScoped<
            BuildingBlocks.Messaging.CustomerIntegrationEvents.ICustomerErasureParticipant,
            Persistence.Purge.BillingCustomerErasureParticipant
        >();
        services.AddScoped<IInvoiceRepository, InvoiceRepository>();
        services.AddScoped<IInvoiceTitleReader, InvoiceTitleReader>();
        // Backfill de orígenes de archivo: lectura de los PDF y publicación por página con outbox.
        services.AddScoped<IInvoicePdfFileReader, InvoicePdfFileReader>();
        services.AddScoped<IClientPaidInvoiceReader, ClientPaidInvoiceReader>();
        services.AddScoped<IIntegrationEventPagePublisher, Messaging.OutboxIntegrationEventPagePublisher>();
        services.AddScoped<IInvoiceSummaryReader, InvoiceSummaryReader>();
        // CP-08: exportación de las facturas de la oficina.
        services.AddScoped<
            Application.Invoices.ExportOfficeInvoices.IInvoiceOfficeExportReader,
            InvoiceOfficeExportReader
        >();
        services.AddScoped<IInvoiceDashboardReader, InvoiceDashboardReader>();
        services.AddScoped<IIssuerProfileRepository, IssuerProfileRepository>();
        services.AddScoped<ITenantBillingSettingsRepository, TenantBillingSettingsRepository>();
        services.AddScoped<IInvoiceNumberSequenceRepository, InvoiceNumberSequenceRepository>();
        services.AddScoped<IUnappliedPaymentRepository, UnappliedPaymentRepository>();
        services.AddSingleton<TimeProvider>(TimeProvider.System);
        services.AddSingleton<BillingMetrics>();
        services.AddSingleton<IBillingMetrics>(sp => sp.GetRequiredService<BillingMetrics>());

        // H-01 — proyección local de permisos. Una sola instancia scoped bajo los tres puertos: los
        // dos ricos que usan los consumers y el angosto que consulta ProjectionPermissionsSource.
        services.AddScoped<AuthzUserPermissionsProjectionRepository>();
        services.AddScoped<IAuthzUserPermissionsProjectionRepository>(sp =>
            sp.GetRequiredService<AuthzUserPermissionsProjectionRepository>()
        );
        services.AddScoped<BuildingBlocks.Permissions.IUserPermissionsProjectionReader>(sp =>
            sp.GetRequiredService<AuthzUserPermissionsProjectionRepository>()
        );
        services.AddScoped<IAuthzRolePermissionsProjectionRepository, AuthzRolePermissionsProjectionRepository>();

        // P2 — visibilidad por-cliente sobre el KIT compartido BuildingBlocks.CustomerVisibility (store de la
        // proyección sobre BillingDbContext + reconciliación que siembra desde Customer con el token M2M de la
        // PlatformTenant). El consumer del snapshot se engancha en Program.cs. Antes era una impl inline
        // (entidad/config/repo/consumer/recon propios); consolidado al kit (misma tabla billing.CustomerAssignmentProjections).
        services.AddCustomerVisibilityProjection<BillingDbContext>();
        services.AddCustomerVisibilityReconciliation<Reconciliation.BillingPlatformTokenProvider>(configuration);
        // Flag de visibilidad por asignación (default OFF hasta sembrar con la reconciliación).
        services
            .AddOptions<BillingVisibilityOptions>()
            .Bind(configuration.GetSection(BillingVisibilityOptions.SectionName));

        // Opción B (recuperación pull bajo demanda) — sin estos dos, ProjectionPermissionsSource
        // trata el miss local como definitivo y Billing queda fail-closed permanente: su proyección
        // solo la alimentan los eventos de cambio de rol, y un usuario que nunca cambia de rol no
        // genera ninguno. Medido en vivo: 0 filas y 403 en todo endpoint autenticado.
        services.AddScoped<BuildingBlocks.Permissions.IUserPermissionsProjectionWriter, PermissionsProjectionWriter>();
        services.AddHttpClient<BuildingBlocks.Permissions.IPermissionsSnapshotClient, PermissionsSnapshotClient>(
            (sp, http) =>
            {
                var opt = sp.GetRequiredService<IOptions<BillingServiceClientsOptions>>().Value;
                http.BaseAddress = new Uri(NormalizeBaseUrl(opt.AuthBaseUrl));
                http.Timeout = TimeSpan.FromSeconds(15);
            }
        );

        // --- Tokens M2M: un solo proveedor para todos los clientes de servicio (punto 10 del review) ---
        services
            .AddOptions<BillingServiceClientsOptions>()
            .Bind(configuration.GetSection(BillingServiceClientsOptions.SectionName));

        services.AddHttpClient<IServiceTokenProvider, ServiceTokenProvider>(
            (sp, http) =>
            {
                var opt = sp.GetRequiredService<IOptions<BillingServiceClientsOptions>>().Value;
                http.BaseAddress = new Uri(NormalizeBaseUrl(opt.AuthBaseUrl));
                http.Timeout = TimeSpan.FromSeconds(30);
            }
        );

        // --- M2M hacia Documents (generación del PDF de factura) ---
        services
            .AddOptions<BillingDocumentsOptions>()
            .Bind(configuration.GetSection(BillingDocumentsOptions.SectionName));
        services.AddHttpClient<IInvoiceDocumentClient, BillingDocumentsClient>(
            (sp, http) =>
            {
                var opt = sp.GetRequiredService<IOptions<BillingDocumentsOptions>>().Value;
                http.BaseAddress = new Uri(NormalizeBaseUrl(opt.BaseUrl));
                http.Timeout = TimeSpan.FromSeconds(30);
            }
        );

        // --- M2M hacia PaymentClient (ensure del ancla de cobro de la factura, Fase 2A) ---
        services
            .AddOptions<BillingPaymentClientOptions>()
            .Bind(configuration.GetSection(BillingPaymentClientOptions.SectionName));
        services.AddHttpClient<IInvoicePaymentLinkClient, BillingPaymentClient>(
            (sp, http) =>
            {
                var opt = sp.GetRequiredService<IOptions<BillingPaymentClientOptions>>().Value;
                http.BaseAddress = new Uri(NormalizeBaseUrl(opt.BaseUrl));
                http.Timeout = TimeSpan.FromSeconds(30);
            }
        );

        // --- M2M hacia Inventory (descuento de stock al emitir la factura, Fase 3) ---
        services
            .AddOptions<BillingInventoryOptions>()
            .Bind(configuration.GetSection(BillingInventoryOptions.SectionName));
        services.AddHttpClient<IInventoryStockClient, BillingInventoryClient>(
            (sp, http) =>
            {
                var opt = sp.GetRequiredService<IOptions<BillingInventoryOptions>>().Value;
                http.BaseAddress = new Uri(NormalizeBaseUrl(opt.BaseUrl));
                http.Timeout = TimeSpan.FromSeconds(30);
            }
        );

        AddRateLimitTierQuotas(services, configuration);

        // BIL-3b — reconciliación periódica del enlace de cobro y del stock.
        services
            .AddOptions<InvoiceSyncReconciliationOptions>()
            .Bind(configuration.GetSection(InvoiceSyncReconciliationOptions.SectionName));
        services.AddScoped<IInvoiceSyncCandidateQuery, InvoiceSyncCandidateQuery>();
        services.AddScoped<SqlInvoiceSyncReconciliationLock>();
        services.AddHostedService<InvoiceSyncReconciliationJob>();

        // Zona de cada oficina: eventos de Tenant + reconciliación contra su directorio.
        services.AddTenantTimeZoneProjection<BillingDbContext>();
        services.AddTenantTimeZoneReconciliation<Reconciliation.BillingTenantTimeZoneTokenProvider>(configuration);
        services.AddScoped<IOfficeTimeZone, TimeZones.OfficeTimeZone>();

        return services;
    }

    // RateLimit Fase 2 — piezas siempre registradas: el consumer del evento de Subscription
    // (mantiene la proyección al día incluso con el flag apagado) y los lectores concretos. El
    // mapeo a ITenantPlanCodeReader/IPlanRateLimitReader (los que RateLimitQuotaResolver
    // realmente consume) es condicional al flag RateLimit:EnforceTierQuotas — decidido en
    // Program.cs, ANTES de AddTieredRateLimiting().
    private static void AddRateLimitTierQuotas(IServiceCollection services, IConfiguration config)
    {
        // HttpPlanRateLimitReader (BuildingBlocks.Infrastructure.RateLimiting) depende del
        // contrato compartido; a diferencia de Tenant/Customer, Billing no tiene un acquirer de
        // un solo cliente — tiene IServiceTokenProvider (multi-cliente nombrado). El adaptador
        // fija el nombre de cliente "Subscription" (ver SubscriptionServiceTokenAcquirer).
        services.AddTransient<BuildingBlocks.Infrastructure.Security.IServiceTokenAcquirer>(
            sp => new SubscriptionServiceTokenAcquirer(sp.GetRequiredService<IServiceTokenProvider>())
        );

        services.AddScoped<ITenantPlanCodeProjectionRepository, TenantPlanCodeProjectionRepository>();
        services.AddScoped<EfTenantPlanCodeReader>();
        services.AddScoped<CachedTenantPlanCodeReader>(sp => new CachedTenantPlanCodeReader(
            sp.GetRequiredService<BuildingBlocks.Caching.ICacheService>(),
            sp.GetRequiredService<EfTenantPlanCodeReader>()
        ));
        services.AddScoped<
            BuildingBlocks.RateLimiting.ITenantPlanCodeCacheInvalidator,
            TenantPlanCodeCacheInvalidator
        >();

        services.AddOptions<SubscriptionClientOptions>().Bind(config.GetSection(SubscriptionClientOptions.SectionName));
        services.AddHttpClient<HttpPlanRateLimitReader>(
            (sp, http) =>
            {
                var opt = sp.GetRequiredService<IOptions<SubscriptionClientOptions>>().Value;
                http.BaseAddress = new Uri(NormalizeBaseUrl(opt.BaseUrl));
                http.Timeout = TimeSpan.FromSeconds(30);
            }
        );
    }

    private static string NormalizeBaseUrl(string url) => url.EndsWith('/') ? url : url + "/";
}

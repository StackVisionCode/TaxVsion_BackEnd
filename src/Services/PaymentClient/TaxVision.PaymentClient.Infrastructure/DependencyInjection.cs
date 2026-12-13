using BuildingBlocks.Infrastructure.RateLimiting;
using BuildingBlocks.Infrastructure.Redis;
using BuildingBlocks.Infrastructure.Security;
using BuildingBlocks.Permissions;
using BuildingBlocks.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using StackExchange.Redis;
using TaxVision.PaymentClient.Application.Abstractions;
using TaxVision.PaymentClient.Application.Abstractions.Payments;
using TaxVision.PaymentClient.Application.Admin.Queries;
using TaxVision.PaymentClient.Application.RateLimiting.Abstractions;
using TaxVision.PaymentClient.Infrastructure.Observability;
using TaxVision.PaymentClient.Infrastructure.Persistence;
using TaxVision.PaymentClient.Infrastructure.Persistence.Repositories;
using TaxVision.PaymentClient.Infrastructure.Providers;
using TaxVision.PaymentClient.Infrastructure.Providers.Stripe;
using TaxVision.PaymentClient.Infrastructure.RateLimiting;
using TaxVision.PaymentClient.Infrastructure.Scheduling;
using TaxVision.PaymentClient.Infrastructure.Security;

namespace TaxVision.PaymentClient.Infrastructure;

public static class DependencyInjection
{
    private static bool IsHttpsBase(string value) =>
        Uri.TryCreate(value.Trim(), UriKind.Absolute, out var uri)
        && uri.Scheme == Uri.UriSchemeHttps
        && string.IsNullOrEmpty(uri.Query)
        && string.IsNullOrEmpty(uri.Fragment);

    public static IServiceCollection AddPaymentClientInfrastructure(
        this IServiceCollection services,
        IConfiguration configuration
    )
    {
        var connectionString =
            configuration.GetConnectionString("Default")
            ?? throw new InvalidOperationException("Connection string 'Default' is missing.");

        services.AddDbContext<PaymentClientDbContext>(options => options.UseSqlServer(connectionString));

        services.AddScoped<IUnitOfWork>(provider => provider.GetRequiredService<PaymentClientDbContext>());
        // V2-F5-L11: participante de la purga de oficinas (solo filas locales; no llama al proveedor).
        services.AddScoped<
            BuildingBlocks.Messaging.TenantIntegrationEvents.ITenantPurgeParticipant,
            Purge.PaymentClientTenantPurgeParticipant
        >();
        services.AddScoped<ITenantPaymentRepository, TenantPaymentRepository>();
        services.AddScoped<ITenantPaymentConfigRepository, TenantPaymentConfigRepository>();
        services.AddScoped<ITenantRegistry, TenantRegistry>();
        services.AddScoped<IOfficePaymentAvailability, OfficePaymentAvailability>();
        services.AddScoped<IPaymentAuditLogWriter, PaymentAuditLogWriter>();
        services.AddScoped<IRepublishLedger, RepublishLedger>();
        services.AddScoped<IWebhookEventRepository, WebhookEventRepository>();
        services.AddScoped<IWebhookReviewReader, WebhookReviewReader>();
        services.AddScoped<ITenantPaymentAdminReader, TenantPaymentAdminReader>();
        services.AddScoped<IOfficePaymentProvidersReader, OfficePaymentProvidersReader>();
        // RBAC Fase 6 — ISessionDenylistReader se registra en Program.cs (AddSessionDenylist vive en
        // BuildingBlocks.Web, capa que Infrastructure no debe referenciar).
        services.AddScoped<IPaymentLinkRepository, PaymentLinkRepository>();
        services.AddScoped<IPayableReferenceRepository, PayableReferenceRepository>();
        services.AddScoped<ITenantConnectAccountRepository, TenantConnectAccountRepository>();
        services.AddScoped<IPayoutScheduleRepository, PayoutScheduleRepository>();
        services.AddScoped<ITenantRecurringPaymentRepository, TenantRecurringPaymentRepository>();

        services.AddPaymentProviders();
        services.AddSecretProtection();
        // F3-01 (D-69): re-cifra al arrancar lo que quedó con la clave anterior.
        services.AddScoped<SecretReEncryptionStore>();
        services.AddHostedService<SecretReEncryptionJob>();

        services.Configure<PlatformStripeCredentials>(configuration.GetSection(PlatformStripeCredentials.SectionName));

        // Registro automático del webhook de cada oficina: apagado sin base pública (local).
        services
            .AddOptions<PaymentWebhookOptions>()
            .Bind(configuration.GetSection(PaymentWebhookOptions.SectionName))
            .Validate(
                o => string.IsNullOrWhiteSpace(o.PublicBaseUrl) || IsHttpsBase(o.PublicBaseUrl),
                $"{PaymentWebhookOptions.SectionName}:PublicBaseUrl must be an absolute https URL without query or fragment."
            )
            .Validate(
                o => o.MaxAttempts is >= 1 and <= PaymentWebhookOptions.MaxAttemptsLimit,
                $"{PaymentWebhookOptions.SectionName}:MaxAttempts must be between 1 and {PaymentWebhookOptions.MaxAttemptsLimit}."
            )
            .Validate(
                o => o.RetryDelaySeconds is >= 5 and <= 3600,
                $"{PaymentWebhookOptions.SectionName}:RetryDelaySeconds must be between 5 and 3600."
            )
            .Validate(
                o => o.PendingSweepIntervalMinutes is >= 1 and <= 1440,
                $"{PaymentWebhookOptions.SectionName}:PendingSweepIntervalMinutes must be between 1 and 1440."
            )
            .Validate(
                o => o.PendingMarginMinutes is >= 5 and <= 1440,
                $"{PaymentWebhookOptions.SectionName}:PendingMarginMinutes must be between 5 and 1440."
            )
            .Validate(
                o => o.PendingSweepBatchSize is >= 1 and <= 500,
                $"{PaymentWebhookOptions.SectionName}:PendingSweepBatchSize must be between 1 and 500."
            )
            .ValidateOnStart();
        services.AddSingleton<IStripeConnectGateway, StripeConnectGateway>();

        services.AddTaxVisionRedis(configuration.GetConnectionString("Redis") ?? "localhost:6379");
        services.AddSingleton<IDistributedLockFactory, RedisDistributedLockFactory>();

        // Revisión de pagos atascados esperando al proveedor (StuckPaymentReconciliationJob).
        services
            .AddOptions<StuckPaymentReconciliationOptions>()
            .Bind(configuration.GetSection(StuckPaymentReconciliationOptions.SectionName))
            .Validate(
                o => o.IntervalMinutes is >= 1 and <= 1440,
                $"{StuckPaymentReconciliationOptions.SectionName}:IntervalMinutes must be between 1 and 1440."
            )
            .Validate(
                o => o.StuckAfterMinutes >= 5,
                $"{StuckPaymentReconciliationOptions.SectionName}:StuckAfterMinutes must be at least 5."
            )
            .Validate(
                o =>
                    o.GiveUpAfterDays >= 1
                    && TimeSpan.FromDays(o.GiveUpAfterDays) > TimeSpan.FromMinutes(o.StuckAfterMinutes),
                $"{StuckPaymentReconciliationOptions.SectionName}:GiveUpAfterDays must be at least 1 and longer than StuckAfterMinutes."
            )
            .Validate(
                o => o.BatchSize is >= 1 and <= StuckPaymentReconciliationOptions.MaxBatchSize,
                $"{StuckPaymentReconciliationOptions.SectionName}:BatchSize must be between 1 and {StuckPaymentReconciliationOptions.MaxBatchSize}."
            )
            .ValidateOnStart();

        services.AddSingleton<IPaymentClientMetrics, PaymentClientMetrics>();

        // RBAC Fase 7 (RBAC_Hardening_Plan.md) -- proyeccion local de permisos consultada por
        // ProjectionPermissionsSource cuando Authorization:PermissionsSource="Projection". La misma
        // instancia scoped satisface el puerto local rico (para los consumers) y el puerto
        // compartido y angosto de BuildingBlocks (para la autorizacion), evitando dos lecturas
        // separadas del mismo dato.
        services.AddScoped<UserPermissionsProjectionRepository>();
        services.AddScoped<IUserPermissionsProjectionRepository>(sp =>
            sp.GetRequiredService<UserPermissionsProjectionRepository>()
        );
        services.AddScoped<IUserPermissionsProjectionReader>(sp =>
            sp.GetRequiredService<UserPermissionsProjectionRepository>()
        );
        services.AddScoped<IRolePermissionsProjectionRepository, RolePermissionsProjectionRepository>();

        AddRateLimitTierQuotas(services, configuration);
        return services;
    }

    // RateLimit Fase 2 — piezas siempre registradas: el consumer del evento de Subscription
    // (TenantPlanCodeProjectionConsumer, mantiene la proyección al día incluso con el flag
    // apagado) y los lectores concretos de la proyección local. El mapeo a
    // BuildingBlocks.RateLimiting.ITenantPlanCodeReader/IPlanRateLimitReader que
    // RateLimitQuotaResolver realmente consume vive en Program.cs, condicional al flag
    // RateLimit:EnforceTierQuotas.
    //
    // Auditoria RateLimit hallazgo #2 — PaymentClient nunca tuvo un IServiceTokenAcquirer M2M
    // propio (es un receptor M2M puro vía InternalPayablesController, no un llamador saliente);
    // se agrega uno dedicado solo para que HttpPlanRateLimitReader pueda leer el catálogo de
    // Subscription (ver RateLimiting/ServiceTokenAcquirer.cs), cerrando el gap documentado en
    // Fase 2 — ya no cae a NullPlanRateLimitReader.
    private static void AddRateLimitTierQuotas(IServiceCollection services, IConfiguration configuration)
    {
        services.AddScoped<ITenantPlanCodeProjectionRepository, TenantPlanCodeProjectionRepository>();
        services.AddScoped<EfTenantPlanCodeReader>();
        services.AddScoped<BuildingBlocks.Infrastructure.RateLimiting.CachedTenantPlanCodeReader>(
            sp => new BuildingBlocks.Infrastructure.RateLimiting.CachedTenantPlanCodeReader(
                sp.GetRequiredService<BuildingBlocks.Caching.ICacheService>(),
                sp.GetRequiredService<EfTenantPlanCodeReader>()
            )
        );
        services.AddScoped<
            BuildingBlocks.RateLimiting.ITenantPlanCodeCacheInvalidator,
            TenantPlanCodeCacheInvalidator
        >();

        services
            .AddOptions<ServiceAuthClientOptions>()
            .Bind(configuration.GetSection(ServiceAuthClientOptions.SectionName));
        services.AddHttpClient<IServiceTokenAcquirer, ServiceTokenAcquirer>(
            (sp, http) =>
            {
                var opt = sp.GetRequiredService<IOptions<ServiceAuthClientOptions>>().Value;
                http.BaseAddress = new Uri(NormalizeBaseUrl(opt.AuthBaseUrl));
            }
        );

        services
            .AddOptions<SubscriptionClientOptions>()
            .Bind(configuration.GetSection(SubscriptionClientOptions.SectionName));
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

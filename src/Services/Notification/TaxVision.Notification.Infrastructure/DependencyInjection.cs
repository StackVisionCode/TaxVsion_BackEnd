using BuildingBlocks.CustomerVisibility;
using BuildingBlocks.Infrastructure.RateLimiting;
using BuildingBlocks.Infrastructure.Security;
using BuildingBlocks.Permissions;
using BuildingBlocks.Persistence;
using BuildingBlocks.TenantTimeZones;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;
using TaxVision.Notification.Application.Abstractions;
using TaxVision.Notification.Application.Authorization.Abstractions;
using TaxVision.Notification.Application.Common;
using TaxVision.Notification.Application.Directory.Abstractions;
using TaxVision.Notification.Application.Email.Sending;
using TaxVision.Notification.Application.PlatformOps;
using TaxVision.Notification.Application.RateLimiting.Abstractions;
using TaxVision.Notification.Infrastructure.Directory;
using TaxVision.Notification.Infrastructure.Permissions;
using TaxVision.Notification.Infrastructure.Persistence;
using TaxVision.Notification.Infrastructure.Persistence.Repositories;
using TaxVision.Notification.Infrastructure.PlatformOps;
using TaxVision.Notification.Infrastructure.Push;
using TaxVision.Notification.Infrastructure.RateLimiting;
using TaxVision.Notification.Infrastructure.Reconciliation;
using TaxVision.Notification.Infrastructure.Retention;
using TaxVision.Notification.Infrastructure.Sms;
using TaxVision.Notification.Infrastructure.Storage;
using TaxVision.Notification.Infrastructure.Templates;

namespace TaxVision.Notification.Infrastructure;

public static class DependencyInjection
{
    public static IServiceCollection AddNotificationInfrastructure(
        this IServiceCollection services,
        IConfiguration configuration
    )
    {
        var connectionString =
            configuration.GetConnectionString("Default")
            ?? throw new InvalidOperationException("Connection string 'Default' is missing.");

        services.AddDbContext<NotificationDbContext>(options => options.UseSqlServer(connectionString));

        services.Configure<PortalOptions>(configuration.GetSection(PortalOptions.SectionName));

        // Espejo simétrico del flag COMMUNICATION_INAPP_SOURCE_* para que el rollback
        // (volver al legacy Node) apague también la publicación desde Notification.
        services.Configure<InAppRoutingOptions>(configuration.GetSection(InAppRoutingOptions.SectionName));
        services.AddSingleton<IInAppSourceGate, InAppSourceGate>();

        services.AddScoped<IUnitOfWork>(provider => provider.GetRequiredService<NotificationDbContext>());
        // V2-F5-L11: participante de la purga de oficinas.
        services.AddScoped<
            BuildingBlocks.Messaging.TenantIntegrationEvents.ITenantPurgeParticipant,
            Purge.NotificationTenantPurge
        >();
        services.AddScoped<
            BuildingBlocks.Messaging.CustomerIntegrationEvents.ICustomerErasureParticipant,
            Purge.NotificationCustomerErasureParticipant
        >();
        services.AddScoped<INotificationLogRepository, NotificationLogRepository>();
        services.AddScoped<INotificationLogStatusRepository, NotificationLogRepository>();
        services.AddScoped<INotificationDeliveryStatusReader, NotificationLogRepository>();
        services.AddScoped<ISeatGateNotificationLogRepository, SeatGateNotificationLogRepository>();
        services
            .AddOptions<NotificationRetentionOptions>()
            .Bind(configuration.GetSection(NotificationRetentionOptions.SectionName))
            .Validate(options => options.RetentionMonths > 0, "RetentionMonths must be positive.")
            .Validate(options => options.BatchSize is > 0 and <= 5000, "BatchSize must be between 1 and 5000.")
            .Validate(options => options.IntervalHours > 0, "IntervalHours must be positive.")
            .Validate(options => options.LockMinutes > 0, "LockMinutes must be positive.")
            .ValidateOnStart();
        services.AddScoped<NotificationLogRetentionPurger>();
        services.AddScoped<OutboundEmailBodyRetentionPurger>();
        services.AddScoped<PushDeviceTokenRetentionPurger>();
        services.AddSingleton<INotificationRetentionLock, NotificationRetentionLock>();
        services.AddHostedService<NotificationRetentionJob>();
        services.AddScoped<DemoProspectSendRetentionPurger>();
        services.AddHostedService<DemoProspectSendRetentionJob>();

        // Fase 4 del plan de notificaciones dinámicas — proyecciones locales de permisos
        // (alimentadas por UserRolesChanged/RolePermissionsChanged de Auth) + el resolver
        // que las usa para audiencias ByPermission.
        services.AddScoped<
            INotificationRecipientPermissionsProjectionRepository,
            NotificationRecipientPermissionsProjectionRepository
        >();
        services.AddScoped<
            INotificationRecipientRolePermissionsProjectionRepository,
            NotificationRecipientRolePermissionsProjectionRepository
        >();
        services.AddScoped<ITenantOwnerProjectionRepository, TenantOwnerProjectionRepository>();
        services.AddScoped<ICustomerPortalAccountProjectionRepository, CustomerPortalAccountProjectionRepository>();
        // PD1: vista previa de alcanzabilidad de campañas (una consulta por lote).
        services.AddScoped<ICampaignReachabilityReader, CampaignReachabilityReader>();
        services.AddScoped<IRecipientResolver, RecipientResolver>();
        services.AddScoped<ICustomerAssignmentAudienceRepository, CustomerAssignmentAudienceRepository>();

        // Fase 4 — proyección compartida de asignaciones cliente↔preparador (kit CustomerVisibility):
        // alimenta MailboxAudience de oficina y la validación ABAC por cliente. Se siembra por el job de
        // reconciliación (pull cross-tenant a Customer) + el consumer compartido de eventos en vivo.
        services.AddCustomerVisibilityProjection<NotificationDbContext>();
        services.AddCustomerVisibilityReconciliation<Reconciliation.NotificationPlatformTokenProvider>(configuration);

        // Zona de cada oficina (TenantTimeZones): eventos de Tenant + reconciliación contra su directorio.
        services.AddTenantTimeZoneProjection<NotificationDbContext>();
        services.AddTenantTimeZoneReconciliation<Reconciliation.NotificationTenantTimeZoneTokenProvider>(configuration);
        services.AddScoped<IOfficeTimeZone, TimeZones.OfficeTimeZone>();

        AddCustomerDirectoryReconciliation(services, configuration);
        AddRecipientProjectionReconciliation(services, configuration);
        AddPlatformOpsAlerts(services, configuration);

        // PayFlow (Fase 12) — resuelve la carrera OnboardingRegistrationReady/OnboardingReceiptReady
        // (ver OnboardingReceiptLookup). El cliente M2M al endpoint one-shot de tokens de Auth se
        // registra en Program.cs (necesita HttpClient con BaseAddress, igual que Scribe/CloudStorage).
        services.AddScoped<IOnboardingReceiptLookupRepository, OnboardingReceiptLookupRepository>();

        // RBAC Fase 7 (RBAC_Hardening_Plan.md) -- proyeccion local de permisos para AUTORIZACION,
        // consultada por ProjectionPermissionsSource cuando Authorization:PermissionsSource=
        // "Projection". Distinta de la proyeccion de arriba (Fase 4, fan-out de notificaciones,
        // NotificationRecipientPermissionsProjection) — ver el comentario XML de
        // AuthzUserPermissionsProjection. La misma instancia scoped
        // satisface el puerto local rico (para los consumers) y el puerto compartido y angosto
        // de BuildingBlocks (para la autorizacion), evitando dos lecturas separadas del mismo dato.
        services.AddScoped<AuthzUserPermissionsProjectionRepository>();
        services.AddScoped<IAuthzUserPermissionsProjectionRepository>(sp =>
            sp.GetRequiredService<AuthzUserPermissionsProjectionRepository>()
        );
        services.AddScoped<IUserPermissionsProjectionReader>(sp =>
            sp.GetRequiredService<AuthzUserPermissionsProjectionRepository>()
        );
        services.AddScoped<IAuthzRolePermissionsProjectionRepository, AuthzRolePermissionsProjectionRepository>();

        // Fase 5 — el interruptor que consulta NotificationDispatcher antes de cada envío.
        services.AddScoped<IUserNotificationPreferenceRepository, UserNotificationPreferenceRepository>();

        // Reminder Fase 10 — directorio userId → email. El resolver (Application) compone este repo
        // con la recuperación pull contra Auth, que se registra en Program.cs por ser un HttpClient.
        services.AddScoped<IUserEmailDirectoryRepository, UserEmailDirectoryRepository>();
        services.AddScoped<ICustomerEmailDirectoryRepository, CustomerEmailDirectoryRepository>();
        services.AddScoped<CustomerContactPolicyRepository>();
        services.AddScoped<ICustomerContactPolicyRepository>(sp =>
            sp.GetRequiredService<CustomerContactPolicyRepository>()
        );
        services.AddScoped<ICustomerContactPolicySnapshotWriter>(sp =>
            sp.GetRequiredService<CustomerContactPolicyRepository>()
        );
        services.AddScoped<IClientFormNotificationSettingsRepository, ClientFormNotificationSettingsRepository>();
        services.AddScoped<UserEmailResolver>();
        services.AddScoped<IUserEmailResolver>(sp => sp.GetRequiredService<UserEmailResolver>());
        services.AddScoped<IClientFormPushRetryScheduler, Messaging.ClientFormPushRetryScheduler>();
        services.AddScoped<ISignatureSmsFallbackScheduler, Messaging.SignatureSmsFallbackScheduler>();
        services.AddScoped<IPushDeliveryQueue, Messaging.PushDeliveryQueue>();

        // SMS: por defecto se usa el puente real al microservicio Sms (Infobip resuelve proveedor,
        // opt-out, idempotencia). `Notification:UseSmsBridge=false` cae al stub que solo loguea —
        // útil en dev cuando el servicio Sms no está arriba. Default true (a diferencia del push, que
        // arranca en false por requerir credenciales Firebase): el envío por bus es durable, así que
        // aunque Sms esté caído el mensaje espera en la cola sin perderse.
        var useSmsBridge = configuration.GetValue("Notification:UseSmsBridge", true);
        if (useSmsBridge)
        {
            services.AddScoped<ISmsSender, IntegrationEventSmsSender>();
        }
        else
        {
            services.AddScoped<ISmsSender, LoggingSmsSender>();
        }

        // Fase 7 del plan de notificaciones dinámicas — Notification:UseFcmPush sigue el mismo
        // idiom que Notification:UsePostmasterDispatch (flag explícito, default false hasta
        // tener credenciales reales de Firebase configuradas) en vez del patrón "presence-gated"
        // que usa CmsSignerOptions en Signature para su PFX: acá se prefiere el flag explícito
        // porque el path del JSON de service account puede estar seteado en algunos ambientes
        // (staging) sin querer activar FCM todavía. GetValue<bool> con la clave ausente resuelve
        // a false — coincide con el default seguro (sin credenciales, no intentar inicializar
        // Firebase y arrancar con LoggingPushSender, igual que antes de esta fase).
        services.Configure<FcmOptions>(configuration.GetSection(FcmOptions.SectionName));
        var useFcmPush = configuration.GetValue<bool>("Notification:UseFcmPush");
        if (useFcmPush)
        {
            services.AddScoped<IPushSender, FcmPushSender>();
        }
        else
        {
            services.AddScoped<IPushSender, LoggingPushSender>();
        }
        services.AddScoped<IPushDeviceTokenRepository, PushDeviceTokenRepository>();

        // Timbre de llamadas. El emisor de iPhone se registra siempre; apagado responde "no configurado".
        services.AddScoped<ICallDeviceReader, PushDeviceTokenRepository>();
        services.Configure<TaxVision.Notification.Application.Push.Apple.AppleCallPushDefaults>(
            configuration.GetSection(TaxVision.Notification.Application.Push.Apple.AppleCallPushDefaults.SectionName)
        );
        services.AddSingleton<
            TaxVision.Notification.Application.Push.Apple.IAppleCallPushSettings,
            AppleCallPushSettings
        >();
        services.AddScoped<
            TaxVision.Notification.Application.Push.Apple.IAppleCallPushAccountRepository,
            Persistence.Repositories.AppleCallPushAccountRepository
        >();
        services.AddScoped<TaxVision.Notification.Application.Push.Apple.IAppleCallPushTester, AppleCallPushTester>();
        services.AddSingleton<ApnsTokenProvider>();
        services.AddHttpClient(ApnsVoipPushSender.HttpClientName);
        services.AddScoped<IVoipPushSender, ApnsVoipPushSender>();
        services.AddScoped<TaxVision.Notification.Application.Consumers.Communication.CallRinger>();

        // Acceso por plataforma en campañas: valor de plataforma (permitido) hasta la proyección de la Inv. 05.
        services.AddSingleton<ITenantAppAccess, Push.InheritedTenantAppAccess>();
        services.AddScoped<NotificationDeliveryGate>();
        services.AddScoped<DispatchChannelGate>();
        services.AddScoped<SmsDispatch>();
        services.AddScoped<PushDispatch>();
        services.AddScoped<InAppDispatch>();
        services.AddScoped<NotificationIntentDispatch>();
        services.AddScoped<NotificationDispatcher>();
        services.AddScoped<TaxVision.Notification.Application.Consumers.Signature.SignedDeliveryLinkResolver>();
        services.AddScoped<TaxVision.Notification.Application.Consumers.Calendar.PublicBookings.PublicBookingEmails>();
        services.AddSingleton<TaxVision.Notification.Application.Consumers.AuthAccountTokenReader>();
        services.AddScoped<IPushAttemptRecorder, Notifications.PushAttemptRecorder>();
        services.AddScoped<
            TaxVision.Notification.Application.Email.Sending.Campaign.ICampaignDispatchSendRepository,
            Persistence.Repositories.CampaignDispatchSendRepository
        >();
        services
            .AddOptions<TaxVision.Notification.Application.Email.Sending.Campaign.CampaignDispatchOptions>()
            .Bind(
                configuration.GetSection(
                    TaxVision.Notification.Application.Email.Sending.Campaign.CampaignDispatchOptions.SectionName
                )
            );
        services.AddScoped<ClientFormNotificationSender>();
        services.AddScoped<OffboardingNoticeSender>();
        services.AddScoped<PushLinks>();
        services.AddScoped<IRecipientLocale, RecipientLocaleResolver>();
        services.AddScoped<WalletAlertSender>();
        services.AddScoped<TaxVision.Notification.Application.Consumers.StorageSpaceAlertSender>();

        // Postmaster es el ÚNICO transporte de salida. Hasta 2026-10-02 esto colgaba del flag
        // Notification:UsePostmasterDispatch, cuya rama `false` resolvía contra
        // EmailProviderConfigurations — una tabla vacía en dev y en producción, así que el
        // "rollback" no encendía nada. Un interruptor de emergencia que no funciona es peor que no
        // tenerlo: el día que algo arda, alguien lo gira y pierde una hora entendiendo por qué no
        // pasó nada. Se retiró el flag, sus dos ramas y toda la cadena que las sostenía.
        services.AddScoped<IOfficeReplyToResolver, OfficeReplyToResolver>();
        services.AddScoped<IEmailDispatchGateway, EventBasedEmailDispatchGateway>();
        services.AddScoped<IEmailDeliveryService, PostmasterEmailDeliveryService>();
        services.AddScoped<INotificationLogQueryRepository, NotificationLogQueryRepository>();
        services.AddScoped<Messaging.HandlerBus>();
        services.AddScoped<IIntegrationEventPublisher, Messaging.WolverineIntegrationEventPublisher>();

        // Cifrado compartido de secretos (Encryption:MasterKey) para configuraciones y tokens.
        services.AddSecretProtection();
        // F3-01 (CA-21): cifra al arrancar los tokens push que quedaron en claro.
        services.AddScoped<PushTokenEncryptionStore>();
        services.AddHostedService<PushTokenEncryptionJob>();
        // F3-01 (D-69): re-cifra con la clave propia lo que quedó con la anterior.
        services.AddScoped<KeyRotation.SecretReEncryptionStore>();
        services.AddHostedService<KeyRotation.SecretReEncryptionJob>();
        services.AddProtectedPayloadProtection(configuration);

        // Módulo de plantillas y layouts (metadata en BD; contenido en CloudStorage). Se conserva
        // por su superficie HTTP de gestión de plantillas (GET/POST /notifications/email/templates),
        // que el frontend consume; ya no lo consume el motor de EmailCampaigns (retirado).
        services.Configure<CloudStorageClientOptions>(configuration.GetSection(CloudStorageClientOptions.SectionName));
        services.AddScoped<IEmailTemplateRepository, EmailTemplateRepository>();
        services.AddScoped<IEmailLayoutRepository, EmailLayoutRepository>();
        services.AddSingleton<ITemplateRenderer, FluidTemplateRenderer>();
        services.AddScoped<ITemplateStorageService, TemplateStorageService>();
        services.AddScoped<ILayoutStorageService, LayoutStorageService>();

        // Módulo de envío (correos salientes, entrega asíncrona). IEmailDeliveryService se registra
        // más arriba, gateado por Notification:UsePostmasterDispatch (Fase 19) — no acá.
        services.AddScoped<IOutboundEmailRepository, OutboundEmailRepository>();

        AddCampaignEmail(services, configuration);

        // Observabilidad del ciclo de vida de la suscripción (Expiración/Dunning, Fase 6).
        services.AddSingleton<
            TaxVision.Notification.Application.Abstractions.ISubscriptionEmailMetrics,
            Observability.SubscriptionEmailMetrics
        >();
        services.AddSingleton<
            TaxVision.Notification.Application.Abstractions.IProviderWebhookMetrics,
            Observability.ProviderWebhookMetrics
        >();

        // Observabilidad del dispatcher (Fase 11 del plan de notificaciones) — counter
        // notification.dispatched_total by (kind, channel, outcome).
        services.AddSingleton<
            TaxVision.Notification.Application.Abstractions.INotificationDispatchMetrics,
            Observability.NotificationDispatchMetrics
        >();

        AddRateLimitTierQuotas(services, configuration);

        return services;
    }

    // RateLimit Fase 2 — piezas siempre registradas: el consumer del evento de Subscription
    // (mantiene la proyección al día incluso con el flag apagado) y los lectores concretos. El
    // mapeo a ITenantPlanCodeReader/IPlanRateLimitReader (los que RateLimitQuotaResolver
    // realmente consume) es condicional al flag RateLimit:EnforceTierQuotas — decidido en
    // Program.cs, ANTES de AddTieredRateLimiting(). El forwarding de
    // BuildingBlocks.Infrastructure.Security.IServiceTokenAcquirer ya existe en Program.cs (no se
    // duplica acá).
    /// <summary>
    /// El directorio de clientes se llenaba sólo por eventos, así que los clientes anteriores al
    /// consumer nunca entraban y un evento perdido dejaba un hueco permanente. Sin nadie que repase
    /// la fuente, el correo al cliente se salta en silencio.
    /// </summary>
    private static void AddCustomerDirectoryReconciliation(IServiceCollection services, IConfiguration configuration)
    {
        services
            .AddOptions<NotificationCustomerClientOptions>()
            .Bind(configuration.GetSection(NotificationCustomerClientOptions.SectionName));

        services.AddHttpClient<INotificationCustomerClient, NotificationCustomerClient>(
            (sp, http) =>
            {
                var options = sp.GetRequiredService<IOptions<NotificationCustomerClientOptions>>().Value;
                var baseUrl = options.BaseUrl.TrimEnd('/');
                http.BaseAddress = new Uri($"{baseUrl}/");
                http.Timeout = TimeSpan.FromSeconds(30);
            }
        );

        services.AddHostedService<CustomerDirectoryReconciliationJob>();
    }

    // Correo de campaña, independiente de Postmaster. La cuenta vive en la BD (consola de plataforma); sin fila rige la
    // sección CampaignEmail. El adapter se elige en cada envío.
    private static void AddCampaignEmail(IServiceCollection services, IConfiguration configuration)
    {
        services.Configure<Email.Campaign.CampaignEmailOptions>(
            configuration.GetSection(Email.Campaign.CampaignEmailOptions.SectionName)
        );
        services.AddSingleton<Email.Accounts.PlatformEmailSettings>();
        services.AddSingleton<Email.Accounts.ICampaignEmailSettings>(sp =>
            sp.GetRequiredService<Email.Accounts.PlatformEmailSettings>()
        );
        services.AddSingleton<TaxVision.Notification.Application.Email.Accounts.ISmtp2GoWebhookSecrets>(sp =>
            sp.GetRequiredService<Email.Accounts.PlatformEmailSettings>()
        );
        services.AddSingleton<TaxVision.Notification.Application.Email.Accounts.IPlatformEmailSettingsInvalidator>(sp =>
            sp.GetRequiredService<Email.Accounts.PlatformEmailSettings>()
        );
        services.AddScoped<
            TaxVision.Notification.Application.Email.Accounts.IPlatformEmailAccountRepository,
            Persistence.Repositories.PlatformEmailAccountRepository
        >();
        services.AddScoped<
            TaxVision.Notification.Application.Email.Accounts.IPlatformEmailAccountTester,
            Email.Accounts.PlatformEmailAccountTester
        >();
        services.AddHostedService<Email.Accounts.PlatformEmailAccountSeeder>();

        // Throttle compartido (singleton): reparte los envíos entre handlers paralelos.
        services.AddSingleton<
            TaxVision.Notification.Application.Email.Sending.Campaign.ICampaignEmailThrottle,
            Email.Campaign.CampaignEmailThrottle
        >();
        // La URL sale de la configuración, nunca de la consola. Sin redirecciones: la llave no sale de SMTP2GO.
        services
            .AddHttpClient(
                Email.Campaign.Smtp2GoApiCampaignEmailProvider.ClientName,
                (sp, http) =>
                {
                    var configured =
                        sp.GetRequiredService<Microsoft.Extensions.Options.IOptionsMonitor<Email.Campaign.CampaignEmailOptions>>().CurrentValue.Api.BaseUrl;
                    var baseUrl = string.IsNullOrWhiteSpace(configured) ? "https://api.smtp2go.com/v3/" : configured;
                    http.BaseAddress = new Uri(baseUrl.EndsWith('/') ? baseUrl : baseUrl + "/");
                    http.Timeout = TimeSpan.FromSeconds(30);
                }
            )
            .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler { AllowAutoRedirect = false })
            .RedactLoggedHeaders([Email.Campaign.Smtp2GoApiCampaignEmailProvider.ApiKeyHeader]);
        services.AddScoped<
            TaxVision.Notification.Application.Email.Sending.Campaign.ICampaignEmailProvider,
            Email.Campaign.PlatformCampaignEmailProvider
        >();
    }

    // V2-F8: alertas de operación a los operadores (outbox viejo, dead letters, jobs que fallan).
    private static void AddPlatformOpsAlerts(IServiceCollection services, IConfiguration configuration)
    {
        services
            .AddOptions<PlatformOpsAlertOptions>()
            .Bind(configuration.GetSection(PlatformOpsAlertOptions.SectionName))
            .Validate(
                options =>
                    Uri.TryCreate(options.GatewayBaseUrl, UriKind.Absolute, out var uri)
                    && uri.Scheme is "http" or "https",
                "GatewayBaseUrl must be an absolute HTTP URL."
            )
            .Validate(
                options =>
                    options.IntervalMinutes > 0
                    && options.OutboxAgeMinutes > 0
                    && options.JobConsecutiveFailures > 0
                    && options.ThrottleMinutes > 0
                    && options.MinGapMinutes > 0,
                "PlatformOpsAlerts thresholds must be positive."
            )
            .ValidateOnStart();
        services.TryAddSingleton(TimeProvider.System);
        services.AddHttpClient<IPlatformStatusClient, GatewayPlatformStatusClient>(
            (sp, http) =>
            {
                var options = sp.GetRequiredService<IOptions<PlatformOpsAlertOptions>>().Value;
                http.BaseAddress = new Uri($"{options.GatewayBaseUrl.TrimEnd('/')}/");
                http.Timeout = TimeSpan.FromSeconds(15);
            }
        );
        services.AddSingleton<IPlatformOpsAlertThrottle, RedisPlatformOpsAlertThrottle>();
        services.AddHostedService<PlatformOpsAlertMonitor>();
    }

    private static void AddRecipientProjectionReconciliation(IServiceCollection services, IConfiguration configuration)
    {
        services
            .AddOptions<RecipientProjectionReconciliationOptions>()
            .Bind(configuration.GetSection(RecipientProjectionReconciliationOptions.SectionName))
            .Validate(
                options =>
                    Uri.TryCreate(options.AuthBaseUrl, UriKind.Absolute, out var uri)
                    && uri.Scheme is "http" or "https",
                "AuthBaseUrl must be an absolute HTTP URL."
            )
            .Validate(
                options => options.ReconciliationIntervalHours > 0,
                "ReconciliationIntervalHours must be positive."
            )
            .Validate(
                options => options.ReconciliationPageSize is > 0 and <= 1000,
                "ReconciliationPageSize must be between 1 and 1000."
            )
            .ValidateOnStart();

        services.AddHttpClient<INotificationAuthReconciliationClient, NotificationAuthReconciliationClient>(
            (sp, http) =>
            {
                var options = sp.GetRequiredService<IOptions<RecipientProjectionReconciliationOptions>>().Value;
                http.BaseAddress = new Uri($"{options.AuthBaseUrl.TrimEnd('/')}/");
                http.Timeout = TimeSpan.FromSeconds(30);
            }
        );
        services.AddHostedService<RecipientProjectionReconciliationJob>();
    }

    private static void AddRateLimitTierQuotas(IServiceCollection services, IConfiguration config)
    {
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
                var baseUrl = opt.BaseUrl.EndsWith('/') ? opt.BaseUrl : opt.BaseUrl + "/";
                http.BaseAddress = new Uri(baseUrl);
                http.Timeout = TimeSpan.FromSeconds(30);
            }
        );
    }
}

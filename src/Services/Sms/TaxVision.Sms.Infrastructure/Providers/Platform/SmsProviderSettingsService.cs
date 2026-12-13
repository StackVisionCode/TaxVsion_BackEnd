using BuildingBlocks.Persistence;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using TaxVision.Sms.Application;
using TaxVision.Sms.Application.Platform.Providers;
using TaxVision.Sms.Application.Providers;
using TaxVision.Sms.Domain.Providers;
using TaxVision.Sms.Infrastructure.Locking;

namespace TaxVision.Sms.Infrastructure.Providers.Platform;

/// <summary>
/// Al arrancar copia a la BD las cuentas y el orden de las variables de entorno que aún no tienen fila (refleja lo que
/// ya envía hoy). Luego recarga cada 30 s para que las réplicas vean los cambios de la consola. Nunca tumba el
/// servicio: si algo falla, siguen las variables de entorno.
/// </summary>
public sealed class SmsProviderSettingsService(
    IServiceScopeFactory scopes,
    ISmsProviderSecretCipher cipher,
    ISmsProviderSettingsReloader reloader,
    IJobLeaderLock locks,
    TimeProvider clock,
    ILogger<SmsProviderSettingsService> logger
) : BackgroundService
{
    public static readonly TimeSpan RefreshInterval = TimeSpan.FromSeconds(30);
    private const string SeedLockKey = "sms:platform-providers:seed";

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!cipher.IsAvailable)
        {
            logger.LogWarning("Encryption:MasterKey is not set: SMS providers keep using the environment variables.");
            return;
        }

        try
        {
            await SeedAsync(stoppingToken);
            await reloader.ReloadAsync(stoppingToken);

            using var timer = new PeriodicTimer(RefreshInterval, clock);
            while (await timer.WaitForNextTickAsync(stoppingToken))
                await reloader.ReloadAsync(stoppingToken);
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Apagado normal.
        }
    }

    public async Task SeedAsync(CancellationToken ct)
    {
        try
        {
            await using var lease = await locks.TryAcquireAsync(SeedLockKey, TimeSpan.FromMinutes(2));
            if (lease is null)
                return; // otra réplica siembra

            await using var scope = scopes.CreateAsyncScope();
            var services = scope.ServiceProvider;
            var accounts = services.GetRequiredService<ISmsProviderAccountRepository>();
            var now = clock.GetUtcNow().UtcDateTime;
            var seeded = 0;
            foreach (
                var (code, values) in ConfiguredValues(
                    services.GetRequiredService<IOptionsMonitor<SmsProvidersOptions>>().CurrentValue
                )
            )
            {
                if (await accounts.GetAsync(code, ct) is not null)
                    continue;

                var account = SmsProviderAccount.Configure(null, code, values, cipher.Protect, null, now);
                if (account.IsFailure)
                {
                    // Sin todos los datos o con un formato inesperado: no se siembra y siguen las variables.
                    logger.LogInformation("SMS provider {Provider} was not seeded: {Reason}", code, account.Error.Code);
                    continue;
                }

                account.Value.ClearDomainEvents();
                await accounts.AddAsync(account.Value, ct);
                seeded++;
            }

            if (await accounts.GetRoutingAsync(ct) is null)
            {
                // El orden de hoy ya funciona con lo que hay: solo se exige que el adapter exista.
                var adapters = services.GetRequiredService<ISmsAdapterFactory>();
                var providers = services
                    .GetRequiredService<IOptionsMonitor<SmsProvidersOptions>>()
                    .CurrentValue.Providers;
                var order = SmsProviderOptionsOverlay.OrderOf(
                    services.GetRequiredService<IOptionsMonitor<SmsOptions>>().CurrentValue
                );
                var routing = SmsRoutingPolicy.Set(
                    null,
                    order,
                    code => adapters.TryResolve(code, out _),
                    null,
                    now,
                    code =>
                        providers.TryGetValue(code, out var config) && !string.IsNullOrWhiteSpace(config.CodesSenderId)
                );
                if (routing.IsSuccess)
                {
                    routing.Value.ClearDomainEvents();
                    await accounts.AddRoutingAsync(routing.Value, ct);
                    seeded++;
                }
            }

            if (seeded > 0)
            {
                await services.GetRequiredService<IUnitOfWork>().SaveChangesAsync(ct);
                logger.LogInformation("Seeded {Count} SMS provider setting(s) from configuration.", seeded);
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "SMS provider settings could not be seeded from configuration.");
        }
    }

    /// <summary>Valores crudos de configuración de los proveedores que tienen credencial o URL.</summary>
    internal static IEnumerable<(string Code, Dictionary<string, string?> Values)> ConfiguredValues(
        SmsProvidersOptions options
    )
    {
        foreach (var definition in SmsProviderDefinitions.All)
        {
            if (!options.Providers.TryGetValue(definition.Code, out var config))
                continue;

            var credential = config.Auth.Credential;
            if (string.IsNullOrWhiteSpace(credential) && definition.Code != "generic")
                continue;
            if (definition.Code == "generic" && string.IsNullOrWhiteSpace(config.BaseUrl))
                continue;

            var values = new Dictionary<string, string?>
            {
                [SmsProviderFields.SenderId] = config.SenderId,
                [SmsProviderFields.CodesSenderId] = config.CodesSenderId,
            };
            if (definition.Code == "twilio")
            {
                var separator = credential!.IndexOf(':');
                values[SmsProviderFields.AccountSid] = separator < 0 ? credential : credential[..separator];
                values[SmsProviderFields.AuthToken] = separator < 0 ? null : credential[(separator + 1)..];
            }
            else
            {
                values[SmsProviderFields.BaseUrl] = config.BaseUrl.Trim().TrimEnd('/');
                values[SmsProviderFields.WebhookSecret] = config.Webhook.Secret;
                values[definition.Code == "infobip" ? SmsProviderFields.ApiKey : SmsProviderFields.Credential] =
                    credential;
            }

            yield return (definition.Code, values);
        }
    }
}

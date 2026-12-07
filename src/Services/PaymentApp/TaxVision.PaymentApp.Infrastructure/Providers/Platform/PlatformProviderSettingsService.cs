using BuildingBlocks.Persistence;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using TaxVision.PaymentApp.Application.Abstractions;
using TaxVision.PaymentApp.Application.Abstractions.Payments;
using TaxVision.PaymentApp.Domain.PlatformProviders;
using TaxVision.PaymentApp.Domain.ValueObjects;
using TaxVision.PaymentApp.Infrastructure.Providers.Intellipay;
using TaxVision.PaymentApp.Infrastructure.Providers.PayPal;
using TaxVision.PaymentApp.Infrastructure.Providers.Stripe;
using TaxVision.PaymentApp.Infrastructure.Scheduling;

namespace TaxVision.PaymentApp.Infrastructure.Providers.Platform;

/// <summary>
/// Al arrancar, copia a la BD las credenciales de las variables de entorno de cada proveedor que aún no tiene fila
/// (refleja lo que ya cobra hoy; no cambia nada). Luego recarga la caché cada 30 s para que las réplicas vean los
/// cambios de la consola. Nunca tumba el servicio: si algo falla, siguen las variables de entorno.
/// </summary>
public sealed class PlatformProviderSettingsService(
    IServiceScopeFactory scopes,
    IPlatformProviderSecretCipher cipher,
    IPlatformProviderSettingsReloader reloader,
    IDistributedLockFactory locks,
    TimeProvider time,
    ILogger<PlatformProviderSettingsService> logger
) : BackgroundService
{
    public static readonly TimeSpan RefreshInterval = TimeSpan.FromSeconds(30);
    private const string SeedLockKey = "payment-app:platform-providers:seed";

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!cipher.IsAvailable)
        {
            logger.LogWarning(
                "Encryption:MasterKey is not set: platform payment providers keep using the environment variables."
            );
            return;
        }

        await SeedAsync(stoppingToken);
        await reloader.ReloadAsync(stoppingToken);

        using var timer = new PeriodicTimer(RefreshInterval, time);
        while (await WaitAsync(timer, stoppingToken))
            await reloader.ReloadAsync(stoppingToken);
    }

    private static async Task<bool> WaitAsync(PeriodicTimer timer, CancellationToken ct)
    {
        try
        {
            return await timer.WaitForNextTickAsync(ct);
        }
        catch (OperationCanceledException)
        {
            return false;
        }
    }

    private async Task SeedAsync(CancellationToken ct)
    {
        try
        {
            await using var handle = await locks.TryAcquireAsync(SeedLockKey, TimeSpan.FromMinutes(2), ct);
            if (handle is null)
                return; // otra réplica siembra

            await using var scope = scopes.CreateAsyncScope();
            var services = scope.ServiceProvider;
            var repository = services.GetRequiredService<IPlatformPaymentProviderRepository>();
            var now = time.GetUtcNow().UtcDateTime;
            var seeded = 0;
            foreach (var (code, values) in ConfiguredValues(services))
            {
                if (await repository.GetAsync(code, ct) is not null)
                    continue;

                var provider = PlatformPaymentProvider.SeedFromConfiguration(code, values, cipher.Protect, now);
                if (provider.IsFailure)
                {
                    // Sin todos los datos o con un formato inesperado: no se siembra y siguen las variables.
                    logger.LogInformation(
                        "Platform payment provider {Provider} was not seeded: {Reason}",
                        code,
                        provider.Error.Code
                    );
                    continue;
                }

                provider.Value.ClearDomainEvents();
                await repository.AddAsync(provider.Value, ct);
                seeded++;
            }

            if (seeded > 0)
            {
                await services.GetRequiredService<IUnitOfWork>().SaveChangesAsync(ct);
                logger.LogInformation("Seeded {Count} platform payment provider(s) from configuration.", seeded);
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "Platform payment providers could not be seeded from configuration.");
        }
    }

    /// <summary>Valores crudos de configuración (no los de la BD) por proveedor; vacíos = no configurado.</summary>
    internal static IEnumerable<(PaymentProviderCode Code, Dictionary<string, string?> Values)> ConfiguredValues(
        IServiceProvider services
    )
    {
        var stripe = services.GetRequiredService<IOptionsMonitor<StripeOptions>>().CurrentValue;
        yield return (
            PaymentProviderCode.Stripe,
            new()
            {
                [PlatformProviderFields.SecretKey] = stripe.SecretKey,
                [PlatformProviderFields.WebhookSecret] = stripe.WebhookSecret,
            }
        );

        var payPal = services.GetRequiredService<IOptionsMonitor<PayPalOptions>>().CurrentValue;
        var offline = services.GetRequiredService<IOptionsMonitor<PayPalOfflineFallbackOptions>>().CurrentValue;
        if (!string.IsNullOrWhiteSpace(payPal.ClientId))
            yield return (
                PaymentProviderCode.PayPal,
                new()
                {
                    [PlatformProviderFields.BaseUrl] = payPal.BaseUrl?.TrimEnd('/'),
                    [PlatformProviderFields.ClientId] = payPal.ClientId,
                    [PlatformProviderFields.ClientSecret] = payPal.ClientSecret,
                    [PlatformProviderFields.WebhookId] = payPal.WebhookId,
                    [PlatformProviderFields.OfflineFallbackEnabled] = offline.Enabled ? "true" : "false",
                }
            );

        var intellipay = services.GetRequiredService<IOptionsMonitor<IntellipayOptions>>().CurrentValue;
        yield return (
            PaymentProviderCode.Intellipay,
            new()
            {
                [PlatformProviderFields.MerchantKey] = intellipay.MerchantKey,
                [PlatformProviderFields.ApiKey] = intellipay.ApiKey,
                [PlatformProviderFields.BaseUrl] = intellipay.BaseUrl,
            }
        );
    }
}

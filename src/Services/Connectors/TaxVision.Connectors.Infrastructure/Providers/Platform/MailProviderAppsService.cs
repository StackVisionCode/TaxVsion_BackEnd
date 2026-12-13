using System.Security.Cryptography;
using BuildingBlocks.Persistence;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using TaxVision.Connectors.Application.Abstractions;
using TaxVision.Connectors.Application.Platform.Providers;
using TaxVision.Connectors.Domain.Providers;
using TaxVision.Connectors.Domain.Shared;

namespace TaxVision.Connectors.Infrastructure.Providers.Platform;

/// <summary>
/// Al arrancar copia a la base la app de cada proveedor que aún no tenga ninguna guardada: la misma que ya usan los
/// buzones. Nunca pisa lo guardado. Luego recarga cada 30 s para que todas las réplicas vean los cambios. No tumba el
/// servicio: si algo falla siguen las variables de entorno.
/// </summary>
public sealed class MailProviderAppsService(
    IServiceScopeFactory scopes,
    MailProviderAppsCache cache,
    IEncryptedSecretProtector protector,
    IDistributedLock locks,
    TimeProvider clock,
    ILogger<MailProviderAppsService> logger
) : BackgroundService
{
    public static readonly TimeSpan RefreshInterval = TimeSpan.FromSeconds(30);
    private const string SeedLockKey = "connectors:mail-provider-apps:seed";

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            await SeedAsync(stoppingToken);
            await cache.ReloadAsync(stoppingToken);

            using var timer = new PeriodicTimer(RefreshInterval, clock);
            while (await timer.WaitForNextTickAsync(stoppingToken))
                await cache.ReloadAsync(stoppingToken);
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
            await using var lease = await locks.AcquireAsync(SeedLockKey, TimeSpan.FromMinutes(2), ct);
            if (!lease.IsAcquired)
                return; // otra réplica la copia

            await using var scope = scopes.CreateAsyncScope();
            var repository = scope.ServiceProvider.GetRequiredService<IMailProviderAppRepository>();
            var stored = await repository.ListAsync(ct);
            var seeded = 0;
            foreach (var provider in MailProviderAppFields.Providers)
            {
                if (stored.Any(app => app.Provider == provider) || cache.Configured(provider) is not { } configured)
                    continue;

                var prepared = MailProviderApp.Prepare(null, provider, ValuesOf(configured), fromConfiguration: true);
                if (prepared.IsFailure)
                {
                    logger.LogInformation(
                        "{Provider} app was not copied from configuration: {Reason}",
                        provider,
                        prepared.Error.Message
                    );
                    continue;
                }

                var app = MailProviderApp.Register(
                    prepared.Value,
                    NotificationSecretOf(configured),
                    protector,
                    null,
                    clock.GetUtcNow().UtcDateTime
                );
                app.ClearDomainEvents();
                await repository.AddAsync(app, ct);
                seeded++;
            }

            if (seeded > 0)
            {
                await scope.ServiceProvider.GetRequiredService<IUnitOfWork>().SaveChangesAsync(ct);
                logger.LogInformation("Copied {Count} mail provider app(s) from configuration.", seeded);
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "Mail provider apps could not be copied from configuration.");
        }
    }

    private static Dictionary<string, string?> ValuesOf(MailAppCredentials app)
    {
        var values = new Dictionary<string, string?>
        {
            [MailProviderAppFields.ClientId] = app.ClientId,
            [MailProviderAppFields.ClientSecret] = app.ClientSecret,
        };
        if (app.Provider == ProviderCode.Graph)
        {
            values[MailProviderAppFields.DirectoryId] = app.DirectoryId;
            return values;
        }
        values[MailProviderAppFields.PushTopic] = app.PushTopic;
        values[MailProviderAppFields.PushAudience] = app.PushAudience;
        return values;
    }

    // El de hoy: las subscriptions vivas ya lo devuelven en cada aviso.
    private static string? NotificationSecretOf(MailAppCredentials app) =>
        app.Provider != ProviderCode.Graph ? null
        : string.IsNullOrWhiteSpace(app.NotificationSecret) ? Convert.ToHexString(RandomNumberGenerator.GetBytes(32))
        : app.NotificationSecret;
}

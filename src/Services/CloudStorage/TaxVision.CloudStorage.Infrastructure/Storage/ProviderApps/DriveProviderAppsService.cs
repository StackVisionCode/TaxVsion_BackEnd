using BuildingBlocks.Persistence;
using BuildingBlocks.Results;
using BuildingBlocks.Security;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using TaxVision.CloudStorage.Application.Platform.Providers;
using TaxVision.CloudStorage.Domain.Providers;

namespace TaxVision.CloudStorage.Infrastructure.Storage.ProviderApps;

/// <summary>
/// Al arrancar copia a la base la app de cada proveedor que aún no tenga ninguna guardada (la misma que ya usan los
/// drives) y la anota en las conexiones de antes. Nunca pisa lo guardado. Luego recarga cada 30 s para que todas las
/// réplicas vean los cambios. No tumba el servicio: si algo falla siguen las variables de entorno.
/// </summary>
public sealed class DriveProviderAppsService(
    IServiceScopeFactory scopes,
    DriveProviderAppsCache cache,
    TimeProvider clock,
    ILogger<DriveProviderAppsService> logger
) : BackgroundService
{
    public static readonly TimeSpan RefreshInterval = TimeSpan.FromSeconds(30);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            foreach (var provider in CloudProviderIds.All)
                await SeedAsync(provider, stoppingToken);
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

    public async Task SeedAsync(string provider, CancellationToken ct)
    {
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            var repository = scope.ServiceProvider.GetRequiredService<IDriveProviderAppRepository>();
            var oldest = (await repository.ListAsync(ct)).FirstOrDefault(app => app.Provider == provider);
            if (oldest is null)
                oldest = await CopyFromConfigurationAsync(provider, scope.ServiceProvider, repository, ct);
            if (oldest is null)
                return;

            var tagged = await repository.TagUntaggedConnectionsAsync(provider, oldest.ClientId, ct);
            if (tagged > 0)
                logger.LogInformation("{Count} {Provider} connection(s) tagged with their app.", tagged, provider);
        }
        catch (ConflictException)
        {
            // Otra réplica la copió a la vez: el índice único deja una sola.
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "The {Provider} app could not be copied from configuration.", provider);
        }
    }

    private async Task<DriveProviderApp?> CopyFromConfigurationAsync(
        string provider,
        IServiceProvider services,
        IDriveProviderAppRepository repository,
        CancellationToken ct
    )
    {
        if (cache.Configured(provider) is not { } configured)
            return null;
        var prepared = DriveProviderApp.Prepare(
            null,
            provider,
            new Dictionary<string, string?>
            {
                [DriveProviderAppFields.ClientId] = configured.ClientId,
                [DriveProviderAppFields.ClientSecret] = configured.ClientSecret,
            }
        );
        if (prepared.IsFailure)
        {
            logger.LogInformation(
                "{Provider} app was not copied from configuration: {Reason}",
                provider,
                prepared.Error.Message
            );
            return null;
        }

        var app = DriveProviderApp.Register(
            prepared.Value,
            services.GetRequiredService<ISecretProtector>(),
            null,
            clock.GetUtcNow().UtcDateTime
        );
        app.ClearDomainEvents();
        repository.Add(app);
        await services.GetRequiredService<IUnitOfWork>().SaveChangesAsync(ct);
        logger.LogInformation("Copied the {Provider} app from configuration.", provider);
        return app;
    }
}

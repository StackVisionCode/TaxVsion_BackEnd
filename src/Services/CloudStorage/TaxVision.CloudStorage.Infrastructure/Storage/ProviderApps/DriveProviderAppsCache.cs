using BuildingBlocks.Results;
using BuildingBlocks.Security;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using TaxVision.CloudStorage.Application.Platform.Providers;
using TaxVision.CloudStorage.Domain.Providers;

namespace TaxVision.CloudStorage.Infrastructure.Storage.ProviderApps;

/// <summary>
/// Apps descifradas en memoria. Hasta la primera lectura, o si la base o la llave fallan, vale la de la configuración.
/// Un fallo nunca borra la última lectura buena.
/// </summary>
public sealed class DriveProviderAppsCache(
    IServiceScopeFactory scopes,
    IOptions<GoogleDriveOptions> google,
    IOptions<OneDriveOptions> oneDrive,
    IOptions<DropboxOptions> dropbox,
    TimeProvider clock,
    ILogger<DriveProviderAppsCache> logger
) : IDriveProviderApps, IDriveProviderAppsReloader
{
    /// <summary>Entre dos lecturas pedidas por una app desconocida.</summary>
    private static readonly TimeSpan MinimumReloadGap = TimeSpan.FromSeconds(5);

    private sealed record State(IReadOnlyList<DriveAppCredentials> Apps, DateTimeOffset? LoadedAt);

    private readonly SemaphoreSlim _gate = new(1, 1);
    private volatile State _state = new([], null);

    public Result<DriveAppCredentials> Current(string provider)
    {
        var app = _state.Apps.FirstOrDefault(a => a.Provider == provider && a.IsCurrent) ?? Configured(provider);
        return app is null
            ? Result.Failure<DriveAppCredentials>(DriveProviderAppLookupErrors.NotConfigured)
            : Result.Success(app);
    }

    public async Task<Result<DriveAppCredentials>> FindAsync(string provider, string? clientId, CancellationToken ct)
    {
        if (Known(provider, clientId) is { } known)
            return Result.Success(known);

        // Otra réplica pudo guardarla hace segundos.
        var fresh = _state.LoadedAt is { } loadedAt && clock.GetUtcNow() - loadedAt < MinimumReloadGap;
        if (!fresh)
            await ReloadAsync(ct);
        return Known(provider, clientId) is { } found
            ? Result.Success(found)
            : Result.Failure<DriveAppCredentials>(DriveProviderAppLookupErrors.Unavailable);
    }

    public async Task<bool> ReloadAsync(CancellationToken ct)
    {
        await _gate.WaitAsync(ct);
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            var stored = await scope.ServiceProvider.GetRequiredService<IDriveProviderAppRepository>().ListAsync(ct);
            // La llave de cifrado se pide al usarla: un servicio sin llave arranca igual, como con los permisos.
            var protector = stored.Count == 0 ? null : scope.ServiceProvider.GetRequiredService<ISecretProtector>();
            _state = new State(
                stored.Select(app => Read(app, protector!)).OfType<DriveAppCredentials>().ToList(),
                clock.GetUtcNow()
            );
            return true;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "Drive provider apps could not be reloaded.");
            return false;
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>La app de las variables de entorno; null si no trae client id y secreto.</summary>
    public DriveAppCredentials? Configured(string provider) =>
        provider switch
        {
            CloudProviderIds.GoogleDrive => From(provider, google.Value.ClientId, google.Value.ClientSecret),
            CloudProviderIds.OneDrive => From(provider, oneDrive.Value.ClientId, oneDrive.Value.ClientSecret),
            CloudProviderIds.Dropbox => From(provider, dropbox.Value.ClientId, dropbox.Value.ClientSecret),
            _ => null,
        };

    // Sin client id anotado es una conexión de antes: usaba la de la configuración, que es la más antigua guardada.
    private DriveAppCredentials? Known(string provider, string? clientId)
    {
        var configured = Configured(provider);
        if (clientId is null)
            return _state.Apps.FirstOrDefault(app => app.Provider == provider) ?? configured;
        return _state.Apps.FirstOrDefault(app => app.Provider == provider && Same(app.ClientId, clientId))
            ?? (configured is not null && Same(configured.ClientId, clientId) ? configured : null);
    }

    private DriveAppCredentials? Read(DriveProviderApp app, ISecretProtector protector)
    {
        if (protector.TryUnprotect(app.ProtectedClientSecret, out var secret, out var failure))
            return new DriveAppCredentials(
                app.Provider,
                app.ClientId,
                secret,
                app.Status == DriveProviderAppStatus.Current
            );
        logger.LogWarning("A {Provider} app has a secret that can't be decrypted: {Failure}", app.Provider, failure);
        return null;
    }

    private static DriveAppCredentials? From(string provider, string clientId, string clientSecret) =>
        string.IsNullOrWhiteSpace(clientId) || string.IsNullOrWhiteSpace(clientSecret)
            ? null
            : new DriveAppCredentials(provider, clientId, clientSecret, IsCurrent: true);

    private static bool Same(string left, string right) =>
        string.Equals(left, right, StringComparison.OrdinalIgnoreCase);
}

internal static class DriveProviderAppsExtensions
{
    /// <summary>
    /// La app de una conexión. Si no se puede leer lanza y la copia se reintenta: la conexión no se revoca por esto.
    /// </summary>
    public static async Task<DriveAppCredentials> ForConnectionAsync(
        this IDriveProviderApps apps,
        TenantCloudConnection connection,
        CancellationToken ct
    )
    {
        var app = await apps.FindAsync(connection.Provider, connection.ClientId, ct);
        return app.IsSuccess ? app.Value : throw new InvalidOperationException(app.Error.Message);
    }
}

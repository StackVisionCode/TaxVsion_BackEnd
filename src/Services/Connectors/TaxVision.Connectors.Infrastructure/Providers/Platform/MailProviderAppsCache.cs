using System.Security.Cryptography;
using BuildingBlocks.Results;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using TaxVision.Connectors.Application.Platform.Providers;
using TaxVision.Connectors.Domain.Providers;
using TaxVision.Connectors.Domain.Shared;
using TaxVision.Connectors.Infrastructure.Providers.OAuth;
using TaxVision.Connectors.Infrastructure.Providers.Watch;

namespace TaxVision.Connectors.Infrastructure.Providers.Platform;

/// <summary>
/// Apps descifradas en memoria. Hasta la primera lectura, o si la base o la llave fallan, vale la de la configuración.
/// Un fallo nunca borra la última lectura buena ni da por perdida la app de un buzón.
/// </summary>
public sealed class MailProviderAppsCache(
    IServiceScopeFactory scopes,
    IEncryptedSecretProtector protector,
    IOptions<GoogleOAuthOptions> google,
    IOptions<MicrosoftOAuthOptions> microsoft,
    IOptions<GmailWatchOptions> gmailWatch,
    IOptions<GmailPushWebhookOptions> gmailPush,
    IOptions<GraphWatchOptions> graphWatch,
    TimeProvider clock,
    ILogger<MailProviderAppsCache> logger
) : IMailProviderApps, IMailProviderAppsReloader
{
    /// <summary>Entre dos lecturas pedidas por una app desconocida: un token viejo no puede martillar la base.</summary>
    private static readonly TimeSpan MinimumReloadGap = TimeSpan.FromSeconds(5);

    private sealed record State(
        IReadOnlyList<MailAppCredentials> Apps,
        IReadOnlySet<(ProviderCode, string)> Unreadable,
        DateTimeOffset? LoadedAt
    );

    private readonly SemaphoreSlim _gate = new(1, 1);
    private volatile State _state = new([], new HashSet<(ProviderCode, string)>(), null);

    public Result<MailAppCredentials> Current(ProviderCode provider)
    {
        var app = _state.Apps.FirstOrDefault(a => a.Provider == provider && a.IsCurrent) ?? Configured(provider);
        return app is null
            ? Result.Failure<MailAppCredentials>(MailProviderAppLookupErrors.NotConfigured)
            : Result.Success(app);
    }

    public async Task<Result<MailAppCredentials>> FindAsync(
        ProviderCode provider,
        string clientId,
        CancellationToken ct
    )
    {
        if (Known(provider, clientId) is { } known)
            return Result.Success(known);

        // Otra réplica pudo guardarla hace segundos.
        var fresh = _state.LoadedAt is { } loadedAt && clock.GetUtcNow() - loadedAt < MinimumReloadGap;
        if (!fresh && !await ReloadAsync(ct))
            return Result.Failure<MailAppCredentials>(MailProviderAppLookupErrors.Unavailable);
        if (Known(provider, clientId) is { } found)
            return Result.Success(found);

        return Result.Failure<MailAppCredentials>(
            _state.Unreadable.Contains((provider, clientId.ToLowerInvariant()))
                ? MailProviderAppLookupErrors.Unavailable
                : MailProviderAppLookupErrors.Unknown
        );
    }

    public IReadOnlyList<MailAppCredentials> All(ProviderCode provider)
    {
        var stored = _state.Apps.Where(app => app.Provider == provider).ToList();
        if (Configured(provider) is { } configured && !stored.Any(app => Same(app.ClientId, configured.ClientId)))
            stored.Add(configured);
        return stored;
    }

    public async Task<bool> ReloadAsync(CancellationToken ct)
    {
        await _gate.WaitAsync(ct);
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            var stored = await scope.ServiceProvider.GetRequiredService<IMailProviderAppRepository>().ListAsync(ct);
            var apps = new List<MailAppCredentials>();
            var unreadable = new HashSet<(ProviderCode, string)>();
            foreach (var app in stored)
            {
                if (Read(app) is { } credentials)
                    apps.Add(credentials);
                else
                    unreadable.Add((app.Provider, app.ClientId.ToLowerInvariant()));
            }
            _state = new State(apps, unreadable, clock.GetUtcNow());
            return true;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "Mail provider apps could not be reloaded.");
            return false;
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>La app de las variables de entorno; null si no trae client id y secreto.</summary>
    public MailAppCredentials? Configured(ProviderCode provider) =>
        provider switch
        {
            ProviderCode.Gmail when Present(google.Value.ClientId, google.Value.ClientSecret) => new MailAppCredentials(
                provider,
                google.Value.ClientId,
                google.Value.ClientSecret,
                MailProviderAppFields.DefaultDirectory,
                gmailWatch.Value.TopicName,
                gmailPush.Value.ExpectedAudience,
                null,
                IsCurrent: true
            ),
            ProviderCode.Graph when Present(microsoft.Value.ClientId, microsoft.Value.ClientSecret) =>
                new MailAppCredentials(
                    provider,
                    microsoft.Value.ClientId,
                    microsoft.Value.ClientSecret,
                    string.IsNullOrWhiteSpace(microsoft.Value.TenantId)
                        ? MailProviderAppFields.DefaultDirectory
                        : microsoft.Value.TenantId,
                    null,
                    null,
                    graphWatch.Value.ClientState,
                    IsCurrent: true
                ),
            _ => null,
        };

    private MailAppCredentials? Known(ProviderCode provider, string clientId) =>
        _state.Apps.FirstOrDefault(app => app.Provider == provider && Same(app.ClientId, clientId))
        ?? (Configured(provider) is { } configured && Same(configured.ClientId, clientId) ? configured : null);

    private MailAppCredentials? Read(MailProviderApp app)
    {
        try
        {
            return new MailAppCredentials(
                app.Provider,
                app.ClientId,
                protector.Unprotect(app.ClientSecret),
                app.DirectoryId ?? MailProviderAppFields.DefaultDirectory,
                app.PushTopic,
                app.PushAudience,
                app.NotificationSecret is null ? null : protector.Unprotect(app.NotificationSecret),
                app.Status == MailProviderAppStatus.Current
            );
        }
        catch (CryptographicException)
        {
            logger.LogWarning("A {Provider} app has a secret that can't be decrypted.", app.Provider);
            return null;
        }
    }

    private static bool Same(string left, string right) =>
        string.Equals(left, right, StringComparison.OrdinalIgnoreCase);

    private static bool Present(string clientId, string secret) =>
        !string.IsNullOrWhiteSpace(clientId) && !string.IsNullOrWhiteSpace(secret);
}

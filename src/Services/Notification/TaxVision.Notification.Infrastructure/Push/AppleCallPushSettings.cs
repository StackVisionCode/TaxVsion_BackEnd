using BuildingBlocks.Security;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using TaxVision.Notification.Application.Push.Apple;

namespace TaxVision.Notification.Infrastructure.Push;

/// <summary>Clave de Apple guardada en la BD, descifrada y en memoria 30 s. Si falla una recarga, sigue la última.</summary>
public sealed class AppleCallPushSettings(
    IServiceScopeFactory scopes,
    TimeProvider clock,
    ILogger<AppleCallPushSettings> logger
) : IAppleCallPushSettings
{
    public static readonly TimeSpan Lifetime = TimeSpan.FromSeconds(30);

    private sealed record State(AppleCallPushCredentials? Credentials, DateTimeOffset FreshUntil);

    private readonly SemaphoreSlim _gate = new(1, 1);
    private volatile State? _state;

    public async Task<AppleCallPushCredentials?> CurrentAsync(CancellationToken ct)
    {
        if (_state is { } fresh && fresh.FreshUntil > clock.GetUtcNow())
            return fresh.Credentials;

        await _gate.WaitAsync(ct);
        try
        {
            if (_state is { } reloaded && reloaded.FreshUntil > clock.GetUtcNow())
                return reloaded.Credentials;

            var credentials = await LoadAsync(ct);
            _state = new State(credentials, clock.GetUtcNow() + Lifetime);
            return credentials;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "The Apple call key could not be read; keeping the last known one.");
            if (_state is not { } last)
                return null;

            _state = last with { FreshUntil = clock.GetUtcNow() + Lifetime };
            return last.Credentials;
        }
        finally
        {
            _gate.Release();
        }
    }

    public void Invalidate()
    {
        if (_state is { } state)
            _state = state with { FreshUntil = DateTimeOffset.MinValue };
    }

    private async Task<AppleCallPushCredentials?> LoadAsync(CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var services = scope.ServiceProvider;
        var account = await services.GetRequiredService<IAppleCallPushAccountRepository>().GetAsync(ct);
        if (account is null)
            return null;

        if (!services.GetRequiredService<ISecretProtector>().TryUnprotect(account.ProtectedKey, out var key, out _))
        {
            logger.LogError("The Apple call key can't be decrypted. Upload it again in the console.");
            return null;
        }

        return new(account.Enabled, account.KeyId, account.TeamId, account.BundleId, account.UseSandbox, key);
    }
}

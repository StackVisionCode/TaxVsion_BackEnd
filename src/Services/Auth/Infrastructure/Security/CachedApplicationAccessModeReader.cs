using Microsoft.Extensions.DependencyInjection;
using TaxVision.Auth.Application.Abstractions;
using TaxVision.Auth.Domain.ApplicationAccess;

namespace TaxVision.Auth.Infrastructure.Security;

/// <summary>
/// El modo del acceso por aplicación con caché de 30 s: cada login y refresh no releen la base. Sin fila, rige
/// <c>Enforce</c> (APP-PB). Un cambio la invalida aquí (evento de dominio); otra réplica la toma al vencer.
/// </summary>
public sealed class CachedApplicationAccessModeReader(IServiceScopeFactory scopes) : IApplicationAccessModeReader
{
    private static readonly TimeSpan CacheFor = TimeSpan.FromSeconds(30);

    private sealed record Cached(ApplicationAccessMode Mode, DateTime ExpiresAtUtc);

    private Cached? _cached;

    public async Task<ApplicationAccessMode> GetAsync(CancellationToken ct = default)
    {
        var nowUtc = DateTime.UtcNow;
        if (Volatile.Read(ref _cached) is { } cached && cached.ExpiresAtUtc > nowUtc)
            return cached.Mode;

        await using var scope = scopes.CreateAsyncScope();
        var mode =
            await scope
                .ServiceProvider.GetRequiredService<IPlatformApplicationAccessPolicyRepository>()
                .GetModeAsync(ct)
            ?? PlatformApplicationAccessPolicy.CreateDefault(nowUtc).Mode;
        Volatile.Write(ref _cached, new Cached(mode, nowUtc + CacheFor));
        return mode;
    }

    public void Invalidate() => Volatile.Write(ref _cached, null);
}

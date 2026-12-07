using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using TaxVision.PaymentApp.Application.Abstractions;
using TaxVision.PaymentApp.Application.Abstractions.Payments;
using TaxVision.PaymentApp.Domain.PlatformProviders;
using TaxVision.PaymentApp.Domain.ValueObjects;

namespace TaxVision.PaymentApp.Infrastructure.Providers.Platform;

/// <summary>
/// Credenciales vigentes de los proveedores, descifradas y solo en memoria. Vacía hasta la primera lectura: mientras
/// tanto (o si la BD o la llave fallan) los adapters usan las variables de entorno, como antes.
/// </summary>
public sealed class PlatformProviderSettingsCache(
    IServiceScopeFactory scopes,
    IPlatformProviderSecretCipher cipher,
    TimeProvider time,
    ILogger<PlatformProviderSettingsCache> logger
) : IPlatformProviderSettings, IPlatformProviderSettingsReloader
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private volatile IReadOnlyDictionary<PaymentProviderCode, PlatformProviderSnapshot> _snapshots =
        new Dictionary<PaymentProviderCode, PlatformProviderSnapshot>();

    public PlatformProviderSnapshot? Get(PaymentProviderCode code) => _snapshots.GetValueOrDefault(code);

    public async Task ReloadAsync(CancellationToken ct)
    {
        if (!cipher.IsAvailable)
            return;

        await _gate.WaitAsync(ct);
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            var providers = await scope
                .ServiceProvider.GetRequiredService<IPlatformPaymentProviderRepository>()
                .ListAsync(ct);
            var now = time.GetUtcNow().UtcDateTime;
            var snapshots = new Dictionary<PaymentProviderCode, PlatformProviderSnapshot>();
            foreach (var provider in providers)
            {
                if (Snapshot(provider, now) is { } snapshot)
                    snapshots[provider.Code] = snapshot;
            }

            _snapshots = snapshots;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Se queda con la última lectura buena: nunca deja de cobrar por un fallo al recargar.
            logger.LogWarning(ex, "Platform payment provider settings could not be reloaded.");
        }
        finally
        {
            _gate.Release();
        }
    }

    // Si un secreto no se descifra se descarta el proveedor entero: nunca se mezclan llaves de la BD con las del entorno.
    private PlatformProviderSnapshot? Snapshot(PlatformPaymentProvider provider, DateTime now)
    {
        var current = new Dictionary<string, string>(StringComparer.Ordinal);
        var previous = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var field in provider.Fields)
        {
            if (Read(field.IsSecret, field.Value) is not { } value)
            {
                logger.LogWarning(
                    "Platform payment provider {Provider} has a secret that can't be decrypted.",
                    provider.Code
                );
                return null;
            }

            current[field.Name] = value;
            if (field.PreviousIsValidAt(now) && Read(field.IsSecret, field.PreviousValue!) is { } old)
                previous[field.Name] = old;
        }

        return new PlatformProviderSnapshot(
            provider.Code,
            provider.Mode,
            provider.CredentialsVersion,
            current,
            previous
        );
    }

    private string? Read(bool isSecret, string stored) =>
        !isSecret ? stored
        : cipher.TryUnprotect(stored, out var plaintext) ? plaintext
        : null;
}

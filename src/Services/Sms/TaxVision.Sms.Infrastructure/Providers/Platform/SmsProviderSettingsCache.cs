using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using TaxVision.Sms.Application.Platform.Providers;
using TaxVision.Sms.Domain.Providers;

namespace TaxVision.Sms.Infrastructure.Providers.Platform;

/// <summary>Valores de un proveedor, ya descifrados y solo en memoria.</summary>
public sealed record SmsProviderSnapshot(
    IReadOnlyDictionary<string, string> Current,
    IReadOnlyDictionary<string, string> PreviousStillValid
);

public interface ISmsProviderSettings
{
    SmsProviderSnapshot? Get(string code);

    /// <summary>Orden guardado; vacío = el de la configuración.</summary>
    IReadOnlyList<string> Order { get; }

    /// <summary>Elección guardada; null = la de la configuración.</summary>
    SmsCodeSending? CodeSending { get; }
}

/// <summary>
/// Cuentas y orden vigentes. Vacía hasta la primera lectura: mientras tanto (o si la BD o la llave fallan) los
/// adapters usan las variables de entorno, como antes.
/// </summary>
public sealed class SmsProviderSettingsCache(
    IServiceScopeFactory scopes,
    ISmsProviderSecretCipher cipher,
    TimeProvider clock,
    ILogger<SmsProviderSettingsCache> logger
) : ISmsProviderSettings, ISmsProviderSettingsReloader
{
    private sealed record State(
        IReadOnlyDictionary<string, SmsProviderSnapshot> Providers,
        IReadOnlyList<string> Order,
        SmsCodeSending? CodeSending
    );

    private readonly SemaphoreSlim _gate = new(1, 1);
    private volatile State _state = new(new Dictionary<string, SmsProviderSnapshot>(), [], null);

    public SmsProviderSnapshot? Get(string code) => _state.Providers.GetValueOrDefault(code);

    public IReadOnlyList<string> Order => _state.Order;

    public SmsCodeSending? CodeSending => _state.CodeSending;

    public async Task ReloadAsync(CancellationToken ct)
    {
        if (!cipher.IsAvailable)
            return;

        await _gate.WaitAsync(ct);
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            var repository = scope.ServiceProvider.GetRequiredService<ISmsProviderAccountRepository>();
            var accounts = await repository.ListAsync(ct);
            var routing = await repository.GetRoutingAsync(ct);
            var now = clock.GetUtcNow().UtcDateTime;
            var providers = new Dictionary<string, SmsProviderSnapshot>(StringComparer.Ordinal);
            foreach (var account in accounts)
            {
                if (Snapshot(account, now) is { } snapshot)
                    providers[account.Code] = snapshot;
            }

            _state = new State(providers, routing?.Order ?? [], routing?.CodeSending);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Se queda con la última lectura buena: nunca deja de enviar por un fallo al recargar.
            logger.LogWarning(ex, "SMS provider settings could not be reloaded.");
        }
        finally
        {
            _gate.Release();
        }
    }

    // Si un secreto no se descifra se descarta la cuenta entera: nunca se mezclan credenciales de la BD y del entorno.
    private SmsProviderSnapshot? Snapshot(SmsProviderAccount account, DateTime now)
    {
        var current = new Dictionary<string, string>(StringComparer.Ordinal);
        var previous = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var field in account.Fields)
        {
            if (Read(field.IsSecret, field.Value) is not { } value)
            {
                logger.LogWarning("SMS provider {Provider} has a secret that can't be decrypted.", account.Code);
                return null;
            }

            current[field.Name] = value;
            if (field.PreviousIsValidAt(now) && Read(field.IsSecret, field.PreviousValue!) is { } old)
                previous[field.Name] = old;
        }

        return new SmsProviderSnapshot(current, previous);
    }

    private string? Read(bool isSecret, string stored) =>
        !isSecret ? stored
        : cipher.TryUnprotect(stored, out var plaintext) ? plaintext
        : null;
}

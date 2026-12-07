using System.Globalization;
using BuildingBlocks.Security;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using TaxVision.Notification.Application.Email.Accounts;
using TaxVision.Notification.Domain.Emailing.Accounts;
using TaxVision.Notification.Infrastructure.Email.Campaign;
using Fields = TaxVision.Notification.Domain.Emailing.Accounts.PlatformEmailAccountFields;

namespace TaxVision.Notification.Infrastructure.Email.Accounts;

/// <summary>Configuración vigente del correo de campañas: lo guardado en la BD encima de las variables de entorno.</summary>
public interface ICampaignEmailSettings
{
    Task<CampaignEmailOptions> CurrentAsync(CancellationToken ct);
}

/// <summary>
/// Cuentas de correo guardadas en la BD, descifradas y en memoria 30 s. Sin fila (o si la BD o la llave fallan antes de
/// la primera lectura) rigen las variables de entorno; si falla una recarga, sigue la última lectura buena.
/// </summary>
public sealed class PlatformEmailSettings(
    IServiceScopeFactory scopes,
    IOptionsMonitor<CampaignEmailOptions> configured,
    TimeProvider clock,
    ILogger<PlatformEmailSettings> logger
) : ICampaignEmailSettings, ISmtp2GoWebhookSecrets, IPlatformEmailSettingsInvalidator
{
    public static readonly TimeSpan Lifetime = TimeSpan.FromSeconds(30);

    private sealed record Snapshot(
        IReadOnlyDictionary<string, string> Current,
        IReadOnlyDictionary<string, string> PreviousStillValid
    );

    private sealed record State(IReadOnlyDictionary<string, Snapshot> Accounts, DateTimeOffset FreshUntil);

    private readonly SemaphoreSlim _gate = new(1, 1);
    private volatile State? _state;

    public async Task<CampaignEmailOptions> CurrentAsync(CancellationToken ct)
    {
        var accounts = await AccountsAsync(ct);
        var environment = configured.CurrentValue;
        return accounts.TryGetValue(PlatformEmailAccountDefinitions.Campaigns, out var stored)
            ? Merge(environment, stored.Current)
            : environment;
    }

    public async Task<IReadOnlyList<string>> AcceptedAsync(CancellationToken ct)
    {
        var accounts = await AccountsAsync(ct);
        if (!accounts.TryGetValue(PlatformEmailAccountDefinitions.Smtp2GoWebhook, out var stored))
            return configured.CurrentValue.WebhookSecret is { } secret && !string.IsNullOrWhiteSpace(secret)
                ? [secret]
                : [];

        return stored.PreviousStillValid.TryGetValue(Fields.WebhookSecret, out var previous)
            ? [stored.Current[Fields.WebhookSecret], previous]
            : [stored.Current[Fields.WebhookSecret]];
    }

    public void Invalidate()
    {
        if (_state is { } state)
            _state = state with { FreshUntil = DateTimeOffset.MinValue };
    }

    /// <summary>La cuenta manda en lo suyo; la URL de la API sigue en la configuración.</summary>
    internal static CampaignEmailOptions Merge(
        CampaignEmailOptions environment,
        IReadOnlyDictionary<string, string> values
    )
    {
        var fromAddress = values.GetValueOrDefault(Fields.FromAddress);
        var fromName = values.GetValueOrDefault(Fields.FromName);
        return new CampaignEmailOptions
        {
            Provider =
                values.GetValueOrDefault(Fields.Transport) == CampaignEmailTransports.Api ? "smtp2go-api" : "smtp2go",
            MaxPerMinute = int.Parse(values.GetValueOrDefault(Fields.MaxPerMinute, "0"), CultureInfo.InvariantCulture),
            WebhookSecret = environment.WebhookSecret,
            Smtp = new CampaignEmailOptions.SmtpOptions
            {
                Host = values.GetValueOrDefault(Fields.Host),
                Port = int.Parse(values.GetValueOrDefault(Fields.Port, "2525"), CultureInfo.InvariantCulture),
                UseTls = values.GetValueOrDefault(Fields.UseTls) != "false",
                Username = values.GetValueOrDefault(Fields.Username),
                Password = values.GetValueOrDefault(Fields.Password),
                FromAddress = fromAddress,
                FromName = fromName,
                PublicHostOnly = true,
            },
            Api = new CampaignEmailOptions.ApiOptions
            {
                BaseUrl = environment.Api.BaseUrl,
                ApiKey = values.GetValueOrDefault(Fields.ApiKey),
                FromAddress = fromAddress,
                FromName = fromName,
            },
        };
    }

    private async Task<IReadOnlyDictionary<string, Snapshot>> AccountsAsync(CancellationToken ct)
    {
        if (_state is { } fresh && fresh.FreshUntil > clock.GetUtcNow())
            return fresh.Accounts;

        await _gate.WaitAsync(ct);
        try
        {
            var now = clock.GetUtcNow();
            if (_state is { } reloaded && reloaded.FreshUntil > now)
                return reloaded.Accounts;

            var next = new State(await LoadAsync(now.UtcDateTime, ct), now + Lifetime);
            _state = next;
            return next.Accounts;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "Platform email accounts could not be read; keeping the last known settings.");
            // Con una lectura previa espera otros 30 s; sin ella lo intenta en la siguiente llamada.
            if (_state is not { } last)
                return new Dictionary<string, Snapshot>();

            _state = last with { FreshUntil = clock.GetUtcNow() + Lifetime };
            return last.Accounts;
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task<IReadOnlyDictionary<string, Snapshot>> LoadAsync(DateTime nowUtc, CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var accounts = await scope.ServiceProvider.GetRequiredService<IPlatformEmailAccountRepository>().ListAsync(ct);
        var result = new Dictionary<string, Snapshot>(StringComparer.Ordinal);
        if (accounts.Count == 0)
            return result;

        var protector = scope.ServiceProvider.GetRequiredService<ISecretProtector>();
        foreach (var account in accounts)
        {
            if (Read(account, protector, nowUtc) is { } snapshot)
                result[account.Code] = snapshot;
        }

        return result;
    }

    // Si un secreto no se descifra se descarta la cuenta entera: nunca se mezclan credenciales de la BD y del entorno.
    private Snapshot? Read(PlatformEmailAccount account, ISecretProtector protector, DateTime nowUtc)
    {
        var current = new Dictionary<string, string>(StringComparer.Ordinal);
        var previous = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var field in account.Fields)
        {
            if (Plain(field.Value) is not { } value)
            {
                logger.LogError("Email account {Account} has a secret that can't be decrypted.", account.Code);
                return null;
            }

            current[field.Name] = value;
            if (field.PreviousIsValidAt(nowUtc) && Plain(field.PreviousValue!) is { } old)
                previous[field.Name] = old;

            string? Plain(string stored) =>
                !field.IsSecret ? stored
                : protector.TryUnprotect(stored, out var plaintext, out _) ? plaintext
                : null;
        }

        return new Snapshot(current, previous);
    }
}

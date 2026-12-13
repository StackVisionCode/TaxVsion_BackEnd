using Microsoft.Extensions.Options;
using TaxVision.Sms.Application;
using TaxVision.Sms.Application.Platform.Providers;
using TaxVision.Sms.Domain.Providers;

namespace TaxVision.Sms.Infrastructure.Providers.Platform;

/// <summary>Base pública de los webhooks cuando la configuración no trae una (en producción, el host de la API).</summary>
public sealed record SmsWebhookBaseUrl(Func<string?> Current);

/// <summary>
/// Pone las cuentas y el orden guardados en la BD encima de la configuración. Copia todo lo demás tal cual: los
/// adapters no cambian. Sin nada guardado devuelve una copia idéntica.
/// </summary>
public sealed class SmsProviderOptionsOverlay(
    ISmsProviderSettings settings,
    IOptionsMonitor<SmsProvidersOptions> providers,
    IOptionsMonitor<SmsOptions> routing,
    SmsWebhookBaseUrl? webhookBaseUrl = null
) : ISmsRoutingInUse
{
    public SmsProvidersOptions Providers()
    {
        var configured = providers.CurrentValue;
        var result = new SmsProvidersOptions { PublicWebhookBaseUrl = configured.PublicWebhookBaseUrl };
        foreach (var (code, config) in configured.Providers)
            result.Providers[code] = Copy(config);

        foreach (var definition in SmsProviderDefinitions.All)
        {
            if (settings.Get(definition.Code) is not { } stored)
                continue;
            if (!result.Providers.TryGetValue(definition.Code, out var config))
                result.Providers[definition.Code] = config = new SmsProviderConfig();
            Apply(config, stored);
        }

        if (string.IsNullOrWhiteSpace(result.PublicWebhookBaseUrl) && InfobipCanVerify(result))
            result.PublicWebhookBaseUrl = webhookBaseUrl?.Current();
        return result;
    }

    /// <summary>Opciones de ruteo con el orden guardado, si hay uno.</summary>
    public SmsOptions Routing()
    {
        var configured = routing.CurrentValue;
        return new SmsOptions
        {
            DefaultProvider = configured.DefaultProvider,
            ProviderOrder = settings.Order.Count > 0 ? [.. settings.Order] : configured.ProviderOrder,
            MaxBatchSize = configured.MaxBatchSize,
            ConflictRetryAttempts = configured.ConflictRetryAttempts,
            Reconciliation = configured.Reconciliation,
        };
    }

    public IReadOnlyList<string> Order => OrderOf(Routing());

    public SmsCodeSending CodeSending
    {
        get
        {
            if (settings.CodeSending is { } saved)
                return saved;
            var accounts = Providers().Providers;
            return Order.Any(code =>
                accounts.TryGetValue(code, out var config) && !string.IsNullOrWhiteSpace(config.CodesSenderId)
            )
                ? SmsCodeSending.SeparateNumber
                : SmsCodeSending.SharedNumber;
        }
    }

    /// <summary>Mismo criterio que SmsProviderRouter: el orden manda; si está vacío, el proveedor por defecto.</summary>
    internal static IReadOnlyList<string> OrderOf(SmsOptions options)
    {
        var order = (options.ProviderOrder ?? [])
            .Where(code => !string.IsNullOrWhiteSpace(code))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        return order.Count > 0 ? order : [options.DefaultProvider];
    }

    // Sin secreto de webhook, Infobip recibiría un 401 por cada aviso: sigue solo con la consulta periódica.
    private static bool InfobipCanVerify(SmsProvidersOptions options) =>
        !options.Providers.TryGetValue("infobip", out var infobip)
        || string.IsNullOrWhiteSpace(infobip.Auth.Credential)
        || !string.IsNullOrWhiteSpace(infobip.Webhook.Secret);

    private static void Apply(SmsProviderConfig config, SmsProviderSnapshot stored)
    {
        var values = stored.Current;
        config.BaseUrl = values.GetValueOrDefault(SmsProviderFields.BaseUrl, config.BaseUrl);
        config.SenderId = values.GetValueOrDefault(SmsProviderFields.SenderId, config.SenderId ?? string.Empty);
        config.CodesSenderId = values.GetValueOrDefault(SmsProviderFields.CodesSenderId, config.CodesSenderId);
        config.Webhook.Secret = values.GetValueOrDefault(
            SmsProviderFields.WebhookSecret,
            config.Webhook.Secret ?? string.Empty
        );
        config.Webhook.PreviousSecret = stored.PreviousStillValid.GetValueOrDefault(SmsProviderFields.WebhookSecret);

        if (CredentialOf(values, values) is { } credential)
        {
            config.Auth.Credential = credential;
            // El genérico viene con "none" en appsettings: con credencial guardada hay que mandarla.
            if (string.Equals(config.Auth.Type, "none", StringComparison.OrdinalIgnoreCase))
                config.Auth.Type = "bearer";
        }

        config.Auth.PreviousCredential = stored.PreviousStillValid.ContainsKey(SmsProviderFields.AuthToken)
            ? CredentialOf(values, stored.PreviousStillValid)
            : null;
    }

    /// <summary>Twilio une AccountSid y AuthToken; los demás traen una sola credencial.</summary>
    internal static string? CredentialOf(
        IReadOnlyDictionary<string, string> values,
        IReadOnlyDictionary<string, string> secrets
    ) =>
        secrets.TryGetValue(SmsProviderFields.AuthToken, out var token)
            ? $"{values.GetValueOrDefault(SmsProviderFields.AccountSid)}:{token}"
        : values.TryGetValue(SmsProviderFields.ApiKey, out var apiKey) ? apiKey
        : values.GetValueOrDefault(SmsProviderFields.Credential);

    // Copia lo que el overlay toca; los mapas y las capacidades son de solo lectura y se comparten.
    private static SmsProviderConfig Copy(SmsProviderConfig source) =>
        new()
        {
            BaseUrl = source.BaseUrl,
            SendPath = source.SendPath,
            HttpMethod = source.HttpMethod,
            BodyFormat = source.BodyFormat,
            SenderId = source.SenderId,
            CodesSenderId = source.CodesSenderId,
            Auth = new SmsAuthConfig
            {
                Type = source.Auth.Type,
                HeaderName = source.Auth.HeaderName,
                Credential = source.Auth.Credential,
                PreviousCredential = source.Auth.PreviousCredential,
            },
            RequestMap = source.RequestMap,
            ResponseMap = source.ResponseMap,
            Webhook = new SmsWebhookConfig
            {
                Secret = source.Webhook.Secret,
                PreviousSecret = source.Webhook.PreviousSecret,
                SignatureHeader = source.Webhook.SignatureHeader,
                HmacAlgo = source.Webhook.HmacAlgo,
                ProviderMessageIdPath = source.Webhook.ProviderMessageIdPath,
                StatusPath = source.Webhook.StatusPath,
                ErrorCodePath = source.Webhook.ErrorCodePath,
                EventTypePath = source.Webhook.EventTypePath,
                FromPath = source.Webhook.FromPath,
                ToPath = source.Webhook.ToPath,
                KeywordPath = source.Webhook.KeywordPath,
                StatusMap = source.Webhook.StatusMap,
            },
            Capabilities = source.Capabilities,
        };
}

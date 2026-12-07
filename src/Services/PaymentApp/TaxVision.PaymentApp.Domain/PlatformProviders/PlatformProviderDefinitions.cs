using System.Text.RegularExpressions;
using BuildingBlocks.Results;
using TaxVision.PaymentApp.Domain.ValueObjects;

namespace TaxVision.PaymentApp.Domain.PlatformProviders;

public enum ProviderMode
{
    Test = 1,
    Live = 2,
}

/// <summary>Nombres de los campos tal como viajan en la API y se guardan en la BD.</summary>
public static class PlatformProviderFields
{
    public const string SecretKey = "secretKey";
    public const string WebhookSecret = "webhookSecret";
    public const string BaseUrl = "baseUrl";
    public const string ClientId = "clientId";
    public const string ClientSecret = "clientSecret";
    public const string WebhookId = "webhookId";
    public const string OfflineFallbackEnabled = "offlineFallbackEnabled";
    public const string MerchantKey = "merchantKey";
    public const string ApiKey = "apiKey";
}

/// <summary>Un campo de un proveedor: si es secreto, si es obligatorio, si rota (24 h con el anterior) y su formato.</summary>
public sealed record ProviderFieldDefinition(
    string Name,
    bool IsSecret,
    bool Required,
    bool Rotates,
    Func<string, bool> IsValid
);

/// <summary>Qué campos tiene cada proveedor de la plataforma y de cuál sale el modo Test/Live.</summary>
public sealed record PlatformPaymentProviderDefinition(
    PaymentProviderCode Code,
    IReadOnlyList<ProviderFieldDefinition> Fields,
    string? ModeField,
    Func<string, ProviderMode?> ModeOf,
    ProviderMode DefaultMode
)
{
    public ProviderFieldDefinition? Find(string name) =>
        Fields.FirstOrDefault(field => string.Equals(field.Name, name, StringComparison.Ordinal));
}

public static partial class PlatformPaymentProviderDefinitions
{
    public const int MaxValueLength = 500;
    public const string PayPalSandboxUrl = "https://api-m.sandbox.paypal.com";
    public const string PayPalLiveUrl = "https://api-m.paypal.com";

    private static readonly PlatformPaymentProviderDefinition Stripe = new(
        PaymentProviderCode.Stripe,
        [
            new(PlatformProviderFields.SecretKey, true, true, false, value => StripeSecretKey().IsMatch(value)),
            new(PlatformProviderFields.WebhookSecret, true, true, true, value => StripeWebhookSecret().IsMatch(value)),
        ],
        PlatformProviderFields.SecretKey,
        value =>
            value.Contains("_live_", StringComparison.Ordinal) ? ProviderMode.Live
            : value.Contains("_test_", StringComparison.Ordinal) ? ProviderMode.Test
            : null,
        ProviderMode.Test
    );

    private static readonly PlatformPaymentProviderDefinition PayPal = new(
        PaymentProviderCode.PayPal,
        [
            new(
                PlatformProviderFields.BaseUrl,
                false,
                true,
                false,
                value => value is PayPalSandboxUrl or PayPalLiveUrl
            ),
            new(PlatformProviderFields.ClientId, false, true, false, IsToken),
            new(PlatformProviderFields.ClientSecret, true, true, false, IsToken),
            new(PlatformProviderFields.WebhookId, false, true, true, value => PayPalWebhookId().IsMatch(value)),
            new(
                PlatformProviderFields.OfflineFallbackEnabled,
                false,
                false,
                false,
                value => value is "true" or "false"
            ),
        ],
        PlatformProviderFields.BaseUrl,
        value =>
            value switch
            {
                PayPalLiveUrl => ProviderMode.Live,
                PayPalSandboxUrl => ProviderMode.Test,
                _ => null,
            },
        ProviderMode.Test
    );

    // Intellipay no tiene sandbox: siempre es Live.
    private static readonly PlatformPaymentProviderDefinition Intellipay = new(
        PaymentProviderCode.Intellipay,
        [
            new(PlatformProviderFields.MerchantKey, true, true, false, IsToken),
            new(PlatformProviderFields.ApiKey, true, true, false, IsToken),
            new(PlatformProviderFields.BaseUrl, false, false, false, IsIntellipayUrl),
        ],
        null,
        _ => ProviderMode.Live,
        ProviderMode.Live
    );

    public static IReadOnlyList<PlatformPaymentProviderDefinition> All { get; } = [Stripe, PayPal, Intellipay];

    public static PlatformPaymentProviderDefinition? For(PaymentProviderCode code) =>
        All.FirstOrDefault(definition => definition.Code == code);

    private static bool IsToken(string value) => value.Length <= MaxValueLength && !value.Any(char.IsWhiteSpace);

    // La URL recibe las llaves: solo el dominio de Intellipay.
    private static bool IsIntellipayUrl(string value) =>
        Uri.TryCreate(value, UriKind.Absolute, out var uri)
        && uri.Scheme == Uri.UriSchemeHttps
        && uri.IsDefaultPort
        && uri.UserInfo.Length == 0
        && uri.Host.EndsWith(".cpteller.com", StringComparison.OrdinalIgnoreCase);

    [GeneratedRegex("^(sk|rk)_(test|live)_[A-Za-z0-9]{4,}$")]
    private static partial Regex StripeSecretKey();

    [GeneratedRegex("^whsec_[A-Za-z0-9+/=_-]{4,}$")]
    private static partial Regex StripeWebhookSecret();

    [GeneratedRegex("^[A-Za-z0-9-]{4,64}$")]
    private static partial Regex PayPalWebhookId();
}

public static class PlatformProviderErrors
{
    public static readonly Error NotSupported = new(
        "PlatformProvider.NotSupported",
        "This payment provider can't be configured from the console."
    );

    public static readonly Error LiveNotConfirmed = new(
        "PlatformProvider.LiveNotConfirmed",
        "Switching between test and live mode needs an explicit confirmation."
    );

    public static readonly Error ActorRequired = new("PlatformProvider.ActorRequired", "Actor user id is required.");

    public static Error UnknownField(string name) =>
        new("PlatformProvider.UnknownField", $"The field '{Safe(name)}' doesn't exist for this provider.");

    public static Error FieldRequired(string name) =>
        new("PlatformProvider.FieldRequired", $"The field '{name}' is required.");

    // Nunca repite el valor: puede ser una llave real.
    public static Error FieldInvalid(string name) =>
        new("PlatformProvider.FieldInvalid", $"The value of '{name}' doesn't have the expected format.");

    private static string Safe(string name) => name.Length <= 40 ? name : name[..40];
}

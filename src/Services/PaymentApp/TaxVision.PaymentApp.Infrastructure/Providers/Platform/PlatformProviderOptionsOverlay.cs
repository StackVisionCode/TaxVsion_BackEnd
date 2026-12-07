using TaxVision.PaymentApp.Application.Abstractions.Payments;
using TaxVision.PaymentApp.Domain.PlatformProviders;
using TaxVision.PaymentApp.Domain.ValueObjects;
using TaxVision.PaymentApp.Infrastructure.Providers.Intellipay;
using TaxVision.PaymentApp.Infrastructure.Providers.PayPal;
using TaxVision.PaymentApp.Infrastructure.Providers.Stripe;

namespace TaxVision.PaymentApp.Infrastructure.Providers.Platform;

/// <summary>
/// Pone las credenciales guardadas en la BD encima de las opciones de configuración. Copia todas las demás propiedades
/// tal cual: los adapters no cambian. Sin proveedor guardado devuelve una copia idéntica.
/// </summary>
public sealed class PlatformProviderOptionsOverlay(IPlatformProviderSettings settings)
{
    public StripeOptions Stripe(StripeOptions configured)
    {
        var stored = settings.Get(PaymentProviderCode.Stripe)?.Current;
        return new StripeOptions
        {
            SecretKey = Pick(stored, PlatformProviderFields.SecretKey, configured.SecretKey),
            WebhookSecret = Pick(stored, PlatformProviderFields.WebhookSecret, configured.WebhookSecret),
        };
    }

    public PayPalOptions PayPal(PayPalOptions configured)
    {
        var stored = settings.Get(PaymentProviderCode.PayPal)?.Current;
        return new PayPalOptions
        {
            BaseUrl = Pick(stored, PlatformProviderFields.BaseUrl, configured.BaseUrl),
            ClientId = Pick(stored, PlatformProviderFields.ClientId, configured.ClientId),
            ClientSecret = Pick(stored, PlatformProviderFields.ClientSecret, configured.ClientSecret),
            WebhookId = PickNullable(stored, PlatformProviderFields.WebhookId, configured.WebhookId),
            HttpTimeoutSeconds = configured.HttpTimeoutSeconds,
            AccessTokenCacheTtl = configured.AccessTokenCacheTtl,
        };
    }

    public PayPalOfflineFallbackOptions PayPalOfflineFallback(PayPalOfflineFallbackOptions configured)
    {
        var stored = settings.Get(PaymentProviderCode.PayPal)?.Current;
        var enabled =
            stored is not null
            && stored.TryGetValue(PlatformProviderFields.OfflineFallbackEnabled, out var value)
            && bool.TryParse(value, out var parsed)
                ? parsed
                : configured.Enabled;
        return new PayPalOfflineFallbackOptions
        {
            Enabled = enabled,
            AllowedCertHosts = configured.AllowedCertHosts,
            CertCacheTtl = configured.CertCacheTtl,
            HttpTimeoutSeconds = configured.HttpTimeoutSeconds,
        };
    }

    public IntellipayOptions Intellipay(IntellipayOptions configured)
    {
        var stored = settings.Get(PaymentProviderCode.Intellipay)?.Current;
        return new IntellipayOptions
        {
            MerchantKey = Pick(stored, PlatformProviderFields.MerchantKey, configured.MerchantKey),
            ApiKey = Pick(stored, PlatformProviderFields.ApiKey, configured.ApiKey),
            BaseUrl = Pick(stored, PlatformProviderFields.BaseUrl, configured.BaseUrl),
            HttpTimeoutSeconds = configured.HttpTimeoutSeconds,
            IdempotencyCacheTtl = configured.IdempotencyCacheTtl,
        };
    }

    private static string Pick(IReadOnlyDictionary<string, string>? stored, string field, string configured) =>
        stored is not null && stored.TryGetValue(field, out var value) && !string.IsNullOrWhiteSpace(value)
            ? value
            : configured;

    private static string? PickNullable(
        IReadOnlyDictionary<string, string>? stored,
        string field,
        string? configured
    ) =>
        stored is not null && stored.TryGetValue(field, out var value) && !string.IsNullOrWhiteSpace(value)
            ? value
            : configured;
}

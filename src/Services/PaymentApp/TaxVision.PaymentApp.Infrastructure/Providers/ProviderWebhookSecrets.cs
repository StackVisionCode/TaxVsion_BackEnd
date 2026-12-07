using Microsoft.Extensions.Options;
using TaxVision.PaymentApp.Application.Abstractions.Payments;
using TaxVision.PaymentApp.Domain.PlatformProviders;
using TaxVision.PaymentApp.Domain.ValueObjects;
using TaxVision.PaymentApp.Infrastructure.Providers.PayPal;
using TaxVision.PaymentApp.Infrastructure.Providers.Stripe;

namespace TaxVision.PaymentApp.Infrastructure.Providers;

/// <summary>Único punto que conoce dónde vive cada webhook secret. Intellipay no tiene uno
/// (no soporta HMAC — ver §44.9); Manual tampoco tiene webhooks.</summary>
public sealed class ProviderWebhookSecrets(
    IOptions<StripeOptions> stripeOptions,
    IOptions<PayPalOptions> payPalOptions,
    IPlatformProviderSettings settings
) : IProviderWebhookSecrets
{
    public string? GetWebhookSecret(PaymentProviderCode code) =>
        code switch
        {
            PaymentProviderCode.Stripe => stripeOptions.Value.WebhookSecret,
            _ => null,
        };

    public string? GetWebhookId(PaymentProviderCode code) =>
        code switch
        {
            PaymentProviderCode.PayPal => payPalOptions.Value.WebhookId,
            _ => null,
        };

    // El anterior de la rotación vive solo en la BD (las variables de entorno no rotan).
    public IReadOnlyList<ProviderWebhookCredentials> GetPreviousWebhookCredentials(PaymentProviderCode code)
    {
        var previous = settings.Get(code)?.PreviousStillValid;
        if (previous is null)
            return [];

        return code switch
        {
            PaymentProviderCode.Stripe
                when previous.TryGetValue(PlatformProviderFields.WebhookSecret, out var secret) =>
            [
                new ProviderWebhookCredentials(secret, null),
            ],
            PaymentProviderCode.PayPal when previous.TryGetValue(PlatformProviderFields.WebhookId, out var id) =>
            [
                new ProviderWebhookCredentials(null, id),
            ],
            _ => [],
        };
    }
}

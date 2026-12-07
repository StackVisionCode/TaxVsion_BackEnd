using TaxVision.PaymentApp.Application.Abstractions.Payments;
using TaxVision.PaymentApp.Domain.PlatformProviders;
using TaxVision.PaymentApp.Domain.ValueObjects;
using TaxVision.PaymentApp.Infrastructure.Providers.Intellipay;
using TaxVision.PaymentApp.Infrastructure.Providers.PayPal;
using TaxVision.PaymentApp.Infrastructure.Providers.Platform;
using TaxVision.PaymentApp.Infrastructure.Providers.Stripe;
using Xunit;

namespace TaxVision.PaymentApp.Tests.Infrastructure;

/// <summary>
/// La capa que pone las credenciales de la BD encima de las opciones de configuración. Sin fila en la BD, los adapters
/// tienen que ver exactamente lo mismo que hoy (todas las propiedades, no solo las credenciales).
/// </summary>
public sealed class PlatformProviderOptionsOverlayTests
{
    private static readonly StripeOptions EnvStripe = new() { SecretKey = "sk_test_env1", WebhookSecret = "whsec_env" };

    private static readonly PayPalOptions EnvPayPal = new()
    {
        BaseUrl = "https://api-m.sandbox.paypal.com",
        ClientId = "env-client",
        ClientSecret = "env-secret",
        WebhookId = "ENVHOOK1",
        HttpTimeoutSeconds = 17,
        AccessTokenCacheTtl = TimeSpan.FromMinutes(12),
    };

    private static readonly IntellipayOptions EnvIntellipay = new()
    {
        MerchantKey = "env-merchant",
        ApiKey = "env-api",
        BaseUrl = "https://intellipay.example/api",
        HttpTimeoutSeconds = 21,
        IdempotencyCacheTtl = TimeSpan.FromHours(3),
    };

    private static readonly PayPalOfflineFallbackOptions EnvOffline = new()
    {
        Enabled = true,
        AllowedCertHosts = ["api.paypal.com"],
        CertCacheTtl = TimeSpan.FromHours(2),
        HttpTimeoutSeconds = 4,
    };

    private sealed class Settings(params PlatformProviderSnapshot[] snapshots) : IPlatformProviderSettings
    {
        public PlatformProviderSnapshot? Get(PaymentProviderCode code) => snapshots.FirstOrDefault(s => s.Code == code);
    }

    private static PlatformProviderSnapshot Snapshot(PaymentProviderCode code, Dictionary<string, string> current) =>
        new(code, ProviderMode.Test, 3, current, new Dictionary<string, string>());

    [Fact]
    public void Without_a_stored_provider_every_property_stays_as_configured()
    {
        var overlay = new PlatformProviderOptionsOverlay(new Settings());

        AssertSameProperties(EnvStripe, overlay.Stripe(EnvStripe));
        AssertSameProperties(EnvPayPal, overlay.PayPal(EnvPayPal));
        AssertSameProperties(EnvIntellipay, overlay.Intellipay(EnvIntellipay));
        AssertSameProperties(EnvOffline, overlay.PayPalOfflineFallback(EnvOffline));
    }

    [Fact]
    public void Stored_credentials_replace_only_their_own_fields()
    {
        var overlay = new PlatformProviderOptionsOverlay(
            new Settings(
                Snapshot(
                    PaymentProviderCode.PayPal,
                    new()
                    {
                        [PlatformProviderFields.BaseUrl] = "https://api-m.paypal.com",
                        [PlatformProviderFields.ClientId] = "db-client",
                        [PlatformProviderFields.ClientSecret] = "db-secret",
                        [PlatformProviderFields.WebhookId] = "DBHOOK1",
                        [PlatformProviderFields.OfflineFallbackEnabled] = "false",
                    }
                ),
                Snapshot(
                    PaymentProviderCode.Stripe,
                    new()
                    {
                        [PlatformProviderFields.SecretKey] = "sk_live_db1",
                        [PlatformProviderFields.WebhookSecret] = "whsec_db",
                    }
                )
            )
        );

        var payPal = overlay.PayPal(EnvPayPal);
        Assert.Equal("https://api-m.paypal.com", payPal.BaseUrl);
        Assert.Equal("db-client", payPal.ClientId);
        Assert.Equal("db-secret", payPal.ClientSecret);
        Assert.Equal("DBHOOK1", payPal.WebhookId);
        Assert.Equal(17, payPal.HttpTimeoutSeconds);
        Assert.Equal(TimeSpan.FromMinutes(12), payPal.AccessTokenCacheTtl);
        Assert.False(overlay.PayPalOfflineFallback(EnvOffline).Enabled);
        Assert.Equal(["api.paypal.com"], overlay.PayPalOfflineFallback(EnvOffline).AllowedCertHosts);

        var stripe = overlay.Stripe(EnvStripe);
        Assert.Equal("sk_live_db1", stripe.SecretKey);
        Assert.Equal("whsec_db", stripe.WebhookSecret);
        AssertSameProperties(EnvIntellipay, overlay.Intellipay(EnvIntellipay));
    }

    private static void AssertSameProperties<T>(T expected, T actual)
    {
        Assert.NotNull(actual);
        foreach (var property in typeof(T).GetProperties())
            Assert.Equal(property.GetValue(expected), property.GetValue(actual));
    }
}

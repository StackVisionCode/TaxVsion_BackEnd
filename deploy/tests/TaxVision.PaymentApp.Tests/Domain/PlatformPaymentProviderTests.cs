using TaxVision.PaymentApp.Domain.PlatformProviders;
using TaxVision.PaymentApp.Domain.ValueObjects;
using Xunit;

namespace TaxVision.PaymentApp.Tests.Domain;

public sealed class PlatformPaymentProviderTests
{
    private static readonly DateTime Now = new(2026, 12, 6, 12, 0, 0, DateTimeKind.Utc);
    private static readonly Guid Operator = Guid.Parse("7d3a1f3e-4a55-4c3b-9b0e-2b1f3d9e8a10");

    // Protector de prueba: nunca guarda el texto plano.
    private static string Protect(string plain) => $"cipher({plain.Length})";

    private static Dictionary<string, string?> StripeTest() =>
        new()
        {
            [PlatformProviderFields.SecretKey] = "sk_test_51AbCdEf1234",
            [PlatformProviderFields.WebhookSecret] = "whsec_abc123XYZ",
        };

    [Fact]
    public void Stripe_test_keys_configure_the_provider_in_test_mode()
    {
        var result = PlatformPaymentProvider.Configure(
            null,
            PaymentProviderCode.Stripe,
            StripeTest(),
            confirmLive: false,
            Protect,
            Operator,
            Now
        );

        Assert.True(result.IsSuccess, result.IsFailure ? result.Error.Code : null);
        var provider = result.Value;
        Assert.Equal(ProviderMode.Test, provider.Mode);
        Assert.Equal(1, provider.CredentialsVersion);
        var secretKey = provider.Field(PlatformProviderFields.SecretKey)!;
        Assert.True(secretKey.IsSecret);
        Assert.Equal("1234", secretKey.Hint);
        Assert.DoesNotContain("sk_test_", secretKey.Value);
        Assert.Single(provider.DomainEvents);
    }

    [Fact]
    public void Live_keys_need_an_explicit_confirmation()
    {
        var values = StripeTest();
        values[PlatformProviderFields.SecretKey] = "sk_live_51AbCdEf9999";

        var unconfirmed = PlatformPaymentProvider.Configure(
            null,
            PaymentProviderCode.Stripe,
            values,
            confirmLive: false,
            Protect,
            Operator,
            Now
        );
        var confirmed = PlatformPaymentProvider.Configure(
            null,
            PaymentProviderCode.Stripe,
            values,
            confirmLive: true,
            Protect,
            Operator,
            Now
        );

        Assert.Equal(PlatformProviderErrors.LiveNotConfirmed, unconfirmed.Error);
        Assert.Equal(ProviderMode.Live, confirmed.Value.Mode);
    }

    [Fact]
    public void Going_back_from_live_to_test_also_needs_the_confirmation()
    {
        var live = StripeTest();
        live[PlatformProviderFields.SecretKey] = "sk_live_51AbCdEf9999";
        var provider = PlatformPaymentProvider
            .Configure(null, PaymentProviderCode.Stripe, live, true, Protect, Operator, Now)
            .Value;

        var result = PlatformPaymentProvider.Configure(
            provider,
            PaymentProviderCode.Stripe,
            new Dictionary<string, string?> { [PlatformProviderFields.SecretKey] = "sk_test_51AbCdEf1234" },
            confirmLive: false,
            Protect,
            Operator,
            Now
        );

        Assert.Equal(PlatformProviderErrors.LiveNotConfirmed, result.Error);
        Assert.Equal(ProviderMode.Live, provider.Mode);
    }

    [Fact]
    public void A_key_with_the_wrong_format_is_rejected_without_echoing_it()
    {
        var values = StripeTest();
        values[PlatformProviderFields.SecretKey] = "pk_test_publishable";

        var result = PlatformPaymentProvider.Configure(
            null,
            PaymentProviderCode.Stripe,
            values,
            false,
            Protect,
            Operator,
            Now
        );

        Assert.True(result.IsFailure);
        Assert.Equal("PlatformProvider.FieldInvalid", result.Error.Code);
        Assert.DoesNotContain("pk_test_publishable", result.Error.Message);
    }

    [Fact]
    public void Missing_required_fields_and_unknown_fields_are_rejected()
    {
        var missing = PlatformPaymentProvider.Configure(
            null,
            PaymentProviderCode.Stripe,
            new Dictionary<string, string?> { [PlatformProviderFields.SecretKey] = "sk_test_51AbCdEf1234" },
            false,
            Protect,
            Operator,
            Now
        );
        var unknown = StripeTest();
        unknown["publishableKey"] = "pk_test_x";
        var withUnknown = PlatformPaymentProvider.Configure(
            null,
            PaymentProviderCode.Stripe,
            unknown,
            false,
            Protect,
            Operator,
            Now
        );

        Assert.Equal("PlatformProvider.FieldRequired", missing.Error.Code);
        Assert.Equal("PlatformProvider.UnknownField", withUnknown.Error.Code);
    }

    [Fact]
    public void Empty_values_keep_what_is_stored_and_nothing_changes()
    {
        var provider = PlatformPaymentProvider
            .Configure(null, PaymentProviderCode.Stripe, StripeTest(), false, Protect, Operator, Now)
            .Value;
        provider.ClearDomainEvents();

        var result = PlatformPaymentProvider.Configure(
            provider,
            PaymentProviderCode.Stripe,
            new Dictionary<string, string?>
            {
                [PlatformProviderFields.SecretKey] = "",
                [PlatformProviderFields.WebhookSecret] = null,
            },
            false,
            Protect,
            Operator,
            Now.AddHours(1)
        );

        Assert.True(result.IsSuccess);
        Assert.Equal(1, provider.CredentialsVersion);
        Assert.Empty(provider.DomainEvents);
    }

    [Fact]
    public void A_new_webhook_secret_keeps_the_previous_one_for_24_hours()
    {
        var provider = PlatformPaymentProvider
            .Configure(null, PaymentProviderCode.Stripe, StripeTest(), false, Protect, Operator, Now)
            .Value;
        var before = provider.Field(PlatformProviderFields.WebhookSecret)!.Value;

        PlatformPaymentProvider.Configure(
            provider,
            PaymentProviderCode.Stripe,
            new Dictionary<string, string?> { [PlatformProviderFields.WebhookSecret] = "whsec_rotated999" },
            false,
            Protect,
            Operator,
            Now
        );

        var webhook = provider.Field(PlatformProviderFields.WebhookSecret)!;
        Assert.Equal(before, webhook.PreviousValue);
        Assert.Equal(Now.AddHours(24), webhook.PreviousValidUntilUtc);
        Assert.Equal(2, provider.CredentialsVersion);
    }

    [Fact]
    public void PayPal_mode_follows_the_base_url()
    {
        var sandbox = PlatformPaymentProvider.Configure(
            null,
            PaymentProviderCode.PayPal,
            new Dictionary<string, string?>
            {
                [PlatformProviderFields.BaseUrl] = "https://api-m.sandbox.paypal.com",
                [PlatformProviderFields.ClientId] = "AbC-client",
                [PlatformProviderFields.ClientSecret] = "EFG-secret-1",
                [PlatformProviderFields.WebhookId] = "8PT597110X687430L",
            },
            false,
            Protect,
            Operator,
            Now
        );
        var other = PlatformPaymentProvider.Configure(
            null,
            PaymentProviderCode.PayPal,
            new Dictionary<string, string?>
            {
                [PlatformProviderFields.BaseUrl] = "https://evil.example.com",
                [PlatformProviderFields.ClientId] = "AbC-client",
                [PlatformProviderFields.ClientSecret] = "EFG-secret-1",
                [PlatformProviderFields.WebhookId] = "8PT597110X687430L",
            },
            false,
            Protect,
            Operator,
            Now
        );

        Assert.Equal(ProviderMode.Test, sandbox.Value.Mode);
        Assert.False(sandbox.Value.Field(PlatformProviderFields.ClientId)!.IsSecret);
        Assert.Equal("PlatformProvider.FieldInvalid", other.Error.Code);
    }

    [Fact]
    public void Only_platform_providers_with_a_definition_can_be_configured()
    {
        var result = PlatformPaymentProvider.Configure(
            null,
            PaymentProviderCode.Manual,
            new Dictionary<string, string?>(),
            false,
            Protect,
            Operator,
            Now
        );

        Assert.Equal(PlatformProviderErrors.NotSupported, result.Error);
    }

    [Fact]
    public void Seeding_from_configuration_needs_no_operator_and_no_confirmation()
    {
        var values = StripeTest();
        values[PlatformProviderFields.SecretKey] = "sk_live_51AbCdEf9999";

        var result = PlatformPaymentProvider.SeedFromConfiguration(PaymentProviderCode.Stripe, values, Protect, Now);

        Assert.True(result.IsSuccess);
        Assert.Equal(ProviderMode.Live, result.Value.Mode);
        Assert.Null(result.Value.UpdatedByUserId);
    }
}

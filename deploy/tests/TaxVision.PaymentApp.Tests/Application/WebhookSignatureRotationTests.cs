using BuildingBlocks.Results;
using TaxVision.PaymentApp.Application.Abstractions.Payments;
using TaxVision.PaymentApp.Application.SaaSPayments.Commands.ProcessProviderWebhook;
using TaxVision.PaymentApp.Domain.ValueObjects;
using Xunit;

namespace TaxVision.PaymentApp.Tests.Application;

/// <summary>Durante las 24 h de rotación, un webhook firmado con el secreto anterior se sigue aceptando.</summary>
public sealed class WebhookSignatureRotationTests
{
    private static readonly Error BadSignature = new("Webhook.InvalidSignature", "Invalid signature.");
    private static readonly IReadOnlyDictionary<string, string> Headers = new Dictionary<string, string>();

    private sealed class Secrets(string current, params string[] previous) : IProviderWebhookSecrets
    {
        public string? GetWebhookSecret(PaymentProviderCode code) => current;

        public string? GetWebhookId(PaymentProviderCode code) => null;

        public IReadOnlyList<ProviderWebhookCredentials> GetPreviousWebhookCredentials(PaymentProviderCode code) =>
            previous.Select(secret => new ProviderWebhookCredentials(secret, null)).ToList();
    }

    private static Func<ProviderWebhookVerificationRequest, Task<Result<WebhookVerificationResult>>> SignedWith(
        string secret,
        List<string?> tried
    ) =>
        request =>
        {
            tried.Add(request.SigningSecret);
            return Task.FromResult(
                request.SigningSecret == secret
                    ? Result.Success(new WebhookVerificationResult("evt_1", "payment_intent.succeeded", "{}"))
                    : Result.Failure<WebhookVerificationResult>(BadSignature)
            );
        };

    [Fact]
    public async Task The_current_secret_is_tried_first_and_alone_when_it_matches()
    {
        var tried = new List<string?>();

        var result = await WebhookSignatureVerification.VerifyAsync(
            SignedWith("whsec_new", tried),
            "{}",
            Headers,
            new Secrets("whsec_new", "whsec_old"),
            PaymentProviderCode.Stripe
        );

        Assert.True(result.IsSuccess);
        Assert.Equal(["whsec_new"], tried);
    }

    [Fact]
    public async Task A_webhook_signed_with_the_previous_secret_is_accepted_during_the_rotation()
    {
        var tried = new List<string?>();

        var result = await WebhookSignatureVerification.VerifyAsync(
            SignedWith("whsec_old", tried),
            "{}",
            Headers,
            new Secrets("whsec_new", "whsec_old"),
            PaymentProviderCode.Stripe
        );

        Assert.True(result.IsSuccess);
        Assert.Equal(["whsec_new", "whsec_old"], tried);
    }

    [Fact]
    public async Task Without_a_previous_secret_the_original_error_is_returned()
    {
        var result = await WebhookSignatureVerification.VerifyAsync(
            SignedWith("whsec_other", []),
            "{}",
            Headers,
            new Secrets("whsec_new"),
            PaymentProviderCode.Stripe
        );

        Assert.Equal(BadSignature, result.Error);
    }
}

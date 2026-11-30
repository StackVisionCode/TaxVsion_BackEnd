using BuildingBlocks.Messaging.SignatureIntegrationEvents;
using TaxVision.Signature.Application.Quota;
using TaxVision.Signature.Domain.Quota;
using TaxVision.Signature.Domain.Requests;

namespace TaxVision.Signature.Tests.Quota;

/// <summary>El envío automático desde un formulario también reserva; sin cuota, la solicitud queda sin enviar.</summary>
public sealed class SignatureRequestFromFormQuotaTests
{
    [Fact]
    public async Task The_automatic_send_without_quota_leaves_the_request_unsent()
    {
        var harness = new SignatureQuotaHarness(SignatureQuotaMode.Enforce, limit: 0);
        var request = harness.Ready();

        // El consumidor del formulario publica el mismo comando sin usuario (envío automático).
        var result = await harness.SendAsync(request, sentBy: null);

        Assert.True(result.IsFailure);
        Assert.Equal(SignatureQuotaErrors.ExceededCode, result.Error.Code);
        Assert.Equal(SignatureRequestStatus.Draft, request.Status);
        Assert.Empty(harness.Bus.Messages.OfType<SignatureRequestSentIntegrationEvent>());
        Assert.Contains(harness.Logger.Messages, message => message.Contains("left unsent", StringComparison.Ordinal));
    }

    [Fact]
    public async Task The_automatic_send_with_quota_consumes_one_unit()
    {
        var harness = new SignatureQuotaHarness(SignatureQuotaMode.Enforce, limit: 1);

        var result = await harness.SendAsync(harness.Ready(), sentBy: null);

        Assert.True(result.IsSuccess);
        Assert.Equal(1, harness.CurrentUsage().Used);
    }
}

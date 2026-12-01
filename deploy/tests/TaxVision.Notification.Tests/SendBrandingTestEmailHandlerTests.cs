using System.Reflection;
using BuildingBlocks.RateLimiting;
using BuildingBlocks.Web.RateLimiting;
using TaxVision.Notification.Api.Controllers;
using TaxVision.Notification.Application.Email.Branding;
using TaxVision.Notification.Tests.TestDoubles;

namespace TaxVision.Notification.Tests;

/// <summary>
/// SCR-PB: el correo de prueba de la marca va siempre a quien lo pide (su correo del token), con la marca guardada y
/// por el sistema en nombre de la oficina. Nunca a un destinatario del cuerpo; con límite por usuario.
/// </summary>
public sealed class SendBrandingTestEmailHandlerTests
{
    private static readonly Guid TenantId = Guid.NewGuid();
    private static readonly Guid UserId = Guid.NewGuid();

    [Fact]
    public async Task Recipient_is_always_the_caller()
    {
        var gateway = new RecordingEmailGateway();

        var result = await SendBrandingTestEmailHandler.Handle(
            new SendBrandingTestEmailCommand(TenantId, UserId, "me@office.example", "Es", "corr"),
            new RecordingScribeRenderClient(),
            gateway,
            CancellationToken.None
        );

        Assert.True(result.IsSuccess);
        Assert.Equal("me@office.example", result.Value.SentTo);
        var request = Assert.Single(gateway.Queued);
        Assert.Equal("me@office.example", request.To);
        Assert.Equal(TenantId, request.TenantId);
    }

    [Fact]
    public async Task Uses_the_saved_brand()
    {
        // Scribe pinta con la marca guardada de la oficina del token; Notification no manda marca propia.
        var scribe = new RecordingScribeRenderClient();
        var gateway = new RecordingEmailGateway();

        await SendBrandingTestEmailHandler.Handle(
            new SendBrandingTestEmailCommand(TenantId, UserId, "me@office.example", "En", "corr"),
            scribe,
            gateway,
            CancellationToken.None
        );

        Assert.Equal(SendBrandingTestEmailHandler.EventKey, scribe.LastEventKey);
        Assert.DoesNotContain(scribe.LastVariables.Keys, k => k.StartsWith("brand_", StringComparison.Ordinal));
        Assert.Equal("SystemBranded", Assert.Single(gateway.Queued).SenderPolicy);
    }

    [Fact]
    public async Task Without_an_email_in_the_token_there_is_no_recipient()
    {
        var gateway = new RecordingEmailGateway();

        var result = await SendBrandingTestEmailHandler.Handle(
            new SendBrandingTestEmailCommand(TenantId, UserId, null, "En", "corr"),
            new RecordingScribeRenderClient(),
            gateway,
            CancellationToken.None
        );

        Assert.Equal("EmailBranding.TestRecipientUnavailable", result.Error.Code);
        Assert.Empty(gateway.Queued);
    }

    [Fact]
    public void Request_body_cannot_carry_a_recipient()
    {
        var properties = typeof(EmailBrandingTestController.BrandingTestRequest).GetProperties().Select(p => p.Name);

        Assert.DoesNotContain(properties, p => p is "To" or "Email" or "Recipient" or "Recipients");
    }

    [Fact]
    public void Rate_limit_is_five_every_ten_minutes_per_user()
    {
        var action = typeof(EmailBrandingTestController).GetMethod(nameof(EmailBrandingTestController.Send))!;
        var policy = action.GetCustomAttribute<RateLimitAttribute>()!.PolicyName;

        var definition = RateLimitPolicyCatalog.GetByName(policy);
        Assert.Equal("notification.g.branding_test", definition.Name.Value);
        Assert.Equal(5, definition.BaseQuotaPerMinute);
        Assert.Equal(600, definition.WindowSeconds);
    }
}

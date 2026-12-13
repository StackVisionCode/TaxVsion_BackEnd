using TaxVision.Postmaster.Application.Abstractions;
using TaxVision.Postmaster.Application.Sending;
using TaxVision.Postmaster.Domain.Sending;
using TaxVision.Postmaster.Infrastructure.Sending;

namespace TaxVision.Postmaster.Tests.Mime;

public sealed class MimeMessageBuilderTests
{
    private static SentMessage CreateMessageWithRecipient()
    {
        var message = SentMessage
            .Queue(
                tenantId: Guid.NewGuid(),
                idempotencyKey: Guid.NewGuid().ToString("N"),
                subject: "Welcome",
                fromAddress: "no-reply@taxvision.com",
                stream: EmailStream.Transactional,
                providerCode: "system-smtp",
                notificationLogId: null,
                correlationId: null,
                fromDisplayName: "TaxVision",
                replyTo: null,
                templateKey: null,
                queuedAtUtc: DateTime.UtcNow
            )
            .Value;
        message.AddRecipient("customer@example.com", RecipientType.To, "Customer");
        return message;
    }

    private static ResolvedEmailProvider CreateProvider() =>
        new("system-smtp", "localhost", 1025, false, null, null, "no-reply@taxvision.com", "TaxVision", 60);

    [Fact]
    public void Build_creates_plain_body_when_no_inline_assets()
    {
        var message = CreateMessageWithRecipient();
        var content = new RenderedContent("Welcome", "<p>Hi</p>", "Hi");

        var mimeMessage = MimeMessageBuilder.Build(message, content, CreateProvider(), [], []);

        Assert.Equal("Welcome", mimeMessage.Subject);
        Assert.Single(mimeMessage.To);
        Assert.NotNull(mimeMessage.Body);
        Assert.DoesNotContain(
            "multipart/related",
            mimeMessage.Body!.ContentType.MimeType,
            StringComparison.OrdinalIgnoreCase
        );
    }

    [Fact]
    public void Build_creates_multipart_related_when_inline_assets_present()
    {
        var message = CreateMessageWithRecipient();
        // Sin TextBody: MimeKit no envuelve en multipart/alternative, así el nivel raíz queda
        // directamente en multipart/related (con TextBody, related solo envuelve la parte html).
        var content = new RenderedContent("Welcome", "<p><img src=\"cid:logo\"/></p>", null);
        var inlineAssets = new List<InlineAssetBytes> { new("logo", [1, 2, 3, 4], "image/png", "logo.png") };

        var mimeMessage = MimeMessageBuilder.Build(message, content, CreateProvider(), inlineAssets, []);

        Assert.NotNull(mimeMessage.Body);
        Assert.Equal("multipart", mimeMessage.Body!.ContentType.MediaType);
        Assert.Equal("related", mimeMessage.Body.ContentType.MediaSubtype);
    }

    [Fact]
    public void Build_sets_our_message_id_and_correlation_header()
    {
        var message = CreateMessageWithRecipient();
        var content = new RenderedContent("Welcome", "<p>Hi</p>", "Hi");

        var mime = MimeMessageBuilder.Build(message, content, CreateProvider(), [], []);

        // Con estos dos atamos cada aviso del proveedor a este SentMessage.
        Assert.Equal($"pm.{message.Id:N}@taxvision.com", mime.MessageId);
        Assert.Equal(message.Id.ToString("N"), mime.Headers[MimeMessageBuilder.CorrelationHeaderName]);
    }

    [Fact]
    public void Build_keeps_token_links_out_of_click_tracking()
    {
        // CA-11: firma, pago y reset no pasan por el dominio de rastreo; el enlace común sí.
        var message = CreateMessageWithRecipient();
        var html =
            "<a href=\"https://acme.taxoffix.com/signature/public/Xk3fP9qL2mN8vR4tY7wZ1a\">Sign</a>"
            + "<a href=\"https://acme.taxoffix.com/pay/Xk3fP9qL2mN8vR4tY7wZ1a\">Pay</a>"
            + "<a href=\"https://acme.taxoffix.com/reset-password?token=abc\">Reset</a>"
            + "<a href=\"https://www.irs.gov/refunds\">IRS</a>";
        var content = new RenderedContent("Welcome", html, "Hi");

        var mime = MimeMessageBuilder.Build(message, content, CreateProvider(), [], []);

        Assert.Contains(
            "<a href=\"https://acme.taxoffix.com/signature/public/Xk3fP9qL2mN8vR4tY7wZ1a\" data-no-track no-track>",
            mime.HtmlBody
        );
        Assert.Contains(
            "<a href=\"https://acme.taxoffix.com/pay/Xk3fP9qL2mN8vR4tY7wZ1a\" data-no-track no-track>",
            mime.HtmlBody
        );
        Assert.Contains(
            "<a href=\"https://acme.taxoffix.com/reset-password?token=abc\" data-no-track no-track>",
            mime.HtmlBody
        );
        Assert.Contains("<a href=\"https://www.irs.gov/refunds\">IRS</a>", mime.HtmlBody);
    }
}

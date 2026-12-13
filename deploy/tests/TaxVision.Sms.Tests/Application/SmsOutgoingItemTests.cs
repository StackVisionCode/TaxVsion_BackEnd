using TaxVision.Sms.Application.Messages;
using TaxVision.Sms.Application.Messages.Commands;

namespace TaxVision.Sms.Tests.Application;

// F2-03 (CA-09): el SMS con el enlace de firma sale completo, pero la copia guardada no lleva el enlace.
public sealed class SmsOutgoingItemTests
{
    private const string Body = "Ana, sign your return: https://sign.taxoffix.com/s/abc123TOKEN Reply STOP to opt out.";

    [Theory]
    [InlineData("sig.signer_invited.sms")]
    [InlineData("sig.request_reminder_due.sms")]
    [InlineData("sig.signed_documents_ready.sms")]
    public void A_signature_sms_is_stored_without_its_link(string templateKey)
    {
        var item = SmsOutgoingItem.Prepare(Dto(templateKey), Guid.NewGuid(), DateTime.UtcNow).Value;

        Assert.Equal(Body, item.Body.Value);
        Assert.DoesNotContain("abc123TOKEN", item.StoredBody.Value);
        Assert.Contains("[link removed]", item.StoredBody.Value);
        Assert.StartsWith("Ana, sign your return:", item.StoredBody.Value);
    }

    [Fact]
    public void Any_other_sms_is_stored_as_sent()
    {
        var item = SmsOutgoingItem.Prepare(Dto(null), Guid.NewGuid(), DateTime.UtcNow).Value;

        Assert.Equal(Body, item.StoredBody.Value);
    }

    private static SmsSendItemDto Dto(string? templateKey) =>
        new(Guid.NewGuid(), "+13055550100", Body, null, "key-1", null, TemplateKey: templateKey);
}

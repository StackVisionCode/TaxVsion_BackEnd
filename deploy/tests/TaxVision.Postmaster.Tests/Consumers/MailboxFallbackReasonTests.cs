using TaxVision.Postmaster.Application.Abstractions;
using TaxVision.Postmaster.Domain.Sending;

namespace TaxVision.Postmaster.Tests.Consumers;

/// <summary>Cada caída al sistema guarda su motivo (Email activity, 04 §8.2).</summary>
public sealed class MailboxFallbackReasonTests
{
    [Theory]
    [InlineData(MailboxSendFailure.MailboxUnavailable, "mailbox_failed")]
    [InlineData(MailboxSendFailure.ProviderUnavailable, "provider_failed")]
    public async Task Each_fallback_records_its_reason(MailboxSendFailure failure, string reason)
    {
        var harness = new SenderPolicyHarness();
        harness.ConnectOfficeMailbox();
        harness.MailboxSender.SendReturnValue = new SendResult(false, null, "down", [], MailboxFailure: failure);

        await harness.HandleAsync(SenderPolicyHarness.Event("OfficePreferred", "TenantPreferred"));

        Assert.Equal(reason, harness.Sender.LastMessage!.SenderDecisionReason);
    }

    [Fact]
    public async Task Unknown_outcome_never_falls_back_and_is_recorded()
    {
        var harness = new SenderPolicyHarness();
        harness.ConnectOfficeMailbox();
        harness.MailboxSender.SendReturnValue = new SendResult(
            false,
            null,
            "mailbox.outcomeUnknown: Connectors did not answer in time.",
            [],
            MailboxFailure: MailboxSendFailure.OutcomeUnknown
        );

        await harness.HandleAsync(SenderPolicyHarness.Event("OfficePreferred", "TenantPreferred"));

        Assert.Null(harness.Sender.LastMessage);
        Assert.Equal(SenderDecisionReason.OutcomeUnknown, harness.MailboxSender.LastMessage!.SenderDecisionReason);
        Assert.Equal(SentMessageActivity.Unconfirmed, harness.MailboxSender.LastMessage.Activity);
    }

    [Fact]
    public async Task System_branded_without_reply_to_uses_the_office_contact_email()
    {
        var harness = new SenderPolicyHarness();
        var evt = SenderPolicyHarness.Event("SystemBranded", "System") with { ReplyTo = null };
        harness.TenantDirectory.Names[evt.TenantId] = "Manfer Tax Office";
        harness.TenantDirectory.ContactEmails[evt.TenantId] = "hello@manfer.example";

        await harness.HandleAsync(evt);

        Assert.Equal("hello@manfer.example", harness.Sender.LastMessage!.ReplyTo);
    }
}

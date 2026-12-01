using BuildingBlocks.Messaging.EmailIntegrationEvents;
using Microsoft.Extensions.Logging.Abstractions;
using TaxVision.Postmaster.Application.Abstractions;
using TaxVision.Postmaster.Application.Providers;
using TaxVision.Postmaster.Domain.Providers;
using TaxVision.Postmaster.Domain.Sending;

namespace TaxVision.Postmaster.Tests.Consumers;

/// <summary>Compatibilidad del campo nuevo con pedidos viejos y valores desconocidos (03 §8.3).</summary>
public sealed class SenderPolicyCompatibilityTests
{
    [Fact]
    public async Task Request_without_policy_behaves_as_today()
    {
        var harness = new SenderPolicyHarness();
        harness.ConnectOfficeMailbox();

        await harness.HandleAsync(SenderPolicyHarness.Event(policy: null, scope: "TenantPreferred"));

        Assert.Equal(1, harness.MailboxSender.SendCount);
        Assert.Equal("office_mailbox", harness.MailboxSender.LastMessage!.SenderDecisionReason);
    }

    [Fact]
    public async Task Unknown_policy_is_treated_as_system_only()
    {
        var harness = new SenderPolicyHarness();
        harness.ConnectOfficeMailbox();

        await harness.HandleAsync(SenderPolicyHarness.Event(policy: "Potato", scope: "TenantPreferred"));

        Assert.Equal(0, harness.MailboxSender.SendCount);
        Assert.Equal(SenderPolicy.SystemOnly, harness.Sender.LastMessage!.SenderPolicy);
    }

    [Fact]
    public async Task Office_preferred_without_a_mailbox_records_no_mailbox()
    {
        var harness = new SenderPolicyHarness();

        await harness.HandleAsync(SenderPolicyHarness.Event("OfficePreferred", "TenantPreferred"));

        Assert.Equal("no_mailbox", harness.Sender.LastMessage!.SenderDecisionReason);
    }
}

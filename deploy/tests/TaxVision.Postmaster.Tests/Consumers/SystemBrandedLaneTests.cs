using BuildingBlocks.Messaging.EmailIntegrationEvents;
using Microsoft.Extensions.Logging.Abstractions;
using TaxVision.Postmaster.Application.Abstractions;
using TaxVision.Postmaster.Application.Providers;
using TaxVision.Postmaster.Domain.Providers;
using TaxVision.Postmaster.Domain.Sending;

namespace TaxVision.Postmaster.Tests.Consumers;

/// <summary>
/// La política del pedido decide el carril (SCR-004): <c>SystemBranded</c> sale siempre por el sistema con el
/// nombre y el Reply-To de la oficina, aunque la oficina tenga un buzón conectado.
/// </summary>
public sealed class SystemBrandedLaneTests
{
    [Fact]
    public async Task Never_uses_the_office_mailbox_even_when_one_is_connected()
    {
        var harness = new SenderPolicyHarness();
        harness.ConnectOfficeMailbox();

        await harness.HandleAsync(SenderPolicyHarness.Event("SystemBranded", "System"));

        Assert.Equal(0, harness.MailboxSender.SendCount);
        Assert.NotNull(harness.Sender.LastMessage);
        Assert.Equal(DeliveryLane.SystemProvider, harness.Sender.LastMessage!.DeliveryLane);
        Assert.Equal("system_branded", harness.Sender.LastMessage.SenderDecisionReason);
        Assert.Equal(SenderPolicy.SystemBranded, harness.Sender.LastMessage.SenderPolicy);
    }

    [Fact]
    public async Task Uses_the_office_display_name_and_reply_to()
    {
        var harness = new SenderPolicyHarness();
        var evt = SenderPolicyHarness.Event("SystemBranded", "System");
        harness.TenantDirectory.Names[evt.TenantId] = "Manfer Tax Office";

        await harness.HandleAsync(evt);

        Assert.Equal("Manfer Tax Office (via TaxVision)", harness.Sender.LastMessage!.FromDisplayName);
        Assert.Equal("maria@oficina.example", harness.Sender.LastMessage.ReplyTo);
    }

    [Fact]
    public async Task System_only_signs_with_the_platform_name()
    {
        // Seguridad de la cuenta: la plataforma habla por sí misma, sin «via».
        var harness = new SenderPolicyHarness();
        harness.ConnectOfficeMailbox();
        var evt = SenderPolicyHarness.Event("SystemOnly", "TenantPreferred");
        harness.TenantDirectory.Names[evt.TenantId] = "Manfer Tax Office";

        await harness.HandleAsync(evt);

        Assert.Equal(0, harness.MailboxSender.SendCount);
        Assert.Equal("TaxVision", harness.Sender.LastMessage!.FromDisplayName);
        Assert.Equal("system_only", harness.Sender.LastMessage.SenderDecisionReason);
    }
}

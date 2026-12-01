using TaxVision.Postmaster.Domain.Sending;

namespace TaxVision.Postmaster.Tests.Consumers;

/// <summary>
/// SCR-PC: <c>OfficePreferred</c> usa el buzón solo con el módulo <c>email</c> vigente al enviar. Sin él sale por el
/// sistema en nombre de la oficina; nunca se pierde el correo.
/// </summary>
public sealed class OfficePreferredEntitlementTests
{
    [Fact]
    public async Task Without_the_email_module_it_goes_through_the_system_with_reply_to()
    {
        var harness = new SenderPolicyHarness();
        harness.ConnectOfficeMailbox();
        harness.Modules.Default = ["crm"];
        var evt = SenderPolicyHarness.Event("OfficePreferred", "TenantPreferred");
        harness.TenantDirectory.Names[evt.TenantId] = "Manfer Tax Office";

        await harness.HandleAsync(evt);

        Assert.Equal(0, harness.MailboxSender.SendCount);
        var message = harness.Sender.LastMessage!;
        Assert.Equal(SenderDecisionReason.NoEntitlement, message.SenderDecisionReason);
        Assert.Equal("maria@oficina.example", message.ReplyTo);
        Assert.Equal("Manfer Tax Office (via TaxVision)", message.FromDisplayName);
    }

    [Fact]
    public async Task Without_a_projection_row_it_uses_the_mailbox()
    {
        // Regla existente: sin proyección todavía, la oficina tiene el módulo.
        var harness = new SenderPolicyHarness();
        harness.ConnectOfficeMailbox();
        harness.Modules.Default = null;

        await harness.HandleAsync(SenderPolicyHarness.Event("OfficePreferred", "TenantPreferred"));

        Assert.Equal(1, harness.MailboxSender.SendCount);
    }

    [Fact]
    public async Task Entitlement_lost_while_deferred_never_calls_connectors()
    {
        // Se encoló con el módulo; al momento de enviar ya no lo tiene: sale por el sistema sin tocar el buzón.
        var harness = new SenderPolicyHarness();
        harness.ConnectOfficeMailbox();
        harness.Modules.Answers.Enqueue(["email"]);
        harness.Modules.Default = [];

        await harness.HandleAsync(SenderPolicyHarness.Event("OfficePreferred", "TenantPreferred"));

        Assert.Equal(0, harness.MailboxSender.SendCount);
        Assert.Equal(SenderDecisionReason.NoEntitlement, harness.Sender.LastMessage!.SenderDecisionReason);
        Assert.Equal(DeliveryLane.SystemProvider, harness.Sender.LastMessage.DeliveryLane);
    }

    [Fact]
    public async Task Queued_before_a_downgrade_resolves_with_the_current_entitlement()
    {
        var harness = new SenderPolicyHarness();
        harness.ConnectOfficeMailbox();
        harness.Modules.Default = ["email"];

        await harness.HandleAsync(SenderPolicyHarness.Event("OfficePreferred", "TenantPreferred"));

        // Con el módulo vigente en los dos pasos, sale por el buzón y se lee en cada uno.
        Assert.Equal(1, harness.MailboxSender.SendCount);
        Assert.Equal(2, harness.Modules.Calls);
    }

    [Theory]
    [InlineData("SystemOnly")]
    [InlineData("SystemBranded")]
    public async Task System_only_and_system_branded_never_read_the_entitlement(string policy)
    {
        var harness = new SenderPolicyHarness();
        harness.ConnectOfficeMailbox();

        await harness.HandleAsync(SenderPolicyHarness.Event(policy, "System"));

        Assert.Equal(0, harness.Modules.Calls);
    }
}

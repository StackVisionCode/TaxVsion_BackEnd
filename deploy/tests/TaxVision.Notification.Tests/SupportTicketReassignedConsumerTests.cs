using BuildingBlocks.Common;
using BuildingBlocks.Messaging.CommunicationIntegrationEvents;
using BuildingBlocks.Messaging.NotificationIntegrationEvents;
using BuildingBlocks.Tenancy;
using TaxVision.Notification.Application.Consumers.Communication;
using TaxVision.Notification.Domain.Catalog;
using TaxVision.Notification.Domain.Notifications;
using TaxVision.Notification.Tests.TestDoubles;

namespace TaxVision.Notification.Tests;

/// <summary>Ticket reasignado: campana obligatoria solo al agente nuevo, en el tenant de plataforma.</summary>
public sealed class SupportTicketReassignedConsumerTests
{
    private static readonly Guid OfficeTenantId = Guid.NewGuid();
    private static readonly Guid AgentTenantId = Guid.NewGuid();
    private static readonly Guid PreviousAgentId = Guid.NewGuid();
    private static readonly Guid NewAgentId = Guid.NewGuid();
    private static readonly Guid SupervisorId = Guid.NewGuid();

    [Fact]
    public async Task Reassigned_notifies_the_new_agent_in_the_agent_tenant()
    {
        var harness = new NotificationDispatcherHarness();
        var evt = Reassigned(byUserId: SupervisorId);

        await Handle(evt, harness);

        var row = Assert.Single(InApp(harness));
        Assert.Equal(AgentTenantId, row.TenantId);
        Assert.Equal(NewAgentId, row.RecipientUserId);
        Assert.Equal(NotificationKinds.CommunicationSupportReassigned, row.Kind);
        Assert.Equal(evt.TicketId.ToString(), row.ResourceId);
        Assert.Equal("support_ticket", row.ResourceType);
    }

    [Fact]
    public async Task Event_without_agent_tenant_falls_back_to_the_platform_tenant()
    {
        var harness = new NotificationDispatcherHarness();

        await Handle(Reassigned(byUserId: SupervisorId) with { AgentTenantId = null }, harness);

        Assert.Equal(PlatformTenant.Id, Assert.Single(InApp(harness)).TenantId);
    }

    [Fact]
    public async Task Agent_who_reassigns_to_themselves_is_not_notified()
    {
        var harness = new NotificationDispatcherHarness();

        await Handle(Reassigned(byUserId: NewAgentId), harness);

        Assert.Empty(InApp(harness));
    }

    [Fact]
    public async Task Old_event_without_the_new_agent_is_ignored()
    {
        var harness = new NotificationDispatcherHarness();

        await Handle(Reassigned(byUserId: SupervisorId) with { NewAgentUserId = Guid.Empty }, harness);

        Assert.Empty(InApp(harness));
    }

    [Fact]
    public void Reassigned_kind_is_a_mandatory_in_app_notice_without_email()
    {
        var entry = NotificationCatalog.GetRequired(NotificationKinds.CommunicationSupportReassigned);

        Assert.True(entry.IsMandatoryFor(NotificationChannel.InApp));
        Assert.DoesNotContain(NotificationChannel.Email, entry.AllowedChannels);
        Assert.Equal(NotificationRecipientPolicy.ExplicitUser, entry.RecipientPolicy);
    }

    private static Task Handle(SupportTicketReassignedIntegrationEvent evt, NotificationDispatcherHarness harness) =>
        SupportTicketReassignedConsumer.Handle(evt, harness.Dispatcher, new NoOpCorrelationContext(), default);

    private static SupportTicketReassignedIntegrationEvent Reassigned(Guid byUserId) =>
        new()
        {
            TenantId = OfficeTenantId,
            TicketId = Guid.NewGuid(),
            NewAgentUserId = NewAgentId,
            PreviousAgentUserId = PreviousAgentId,
            ReassignedByUserId = byUserId,
            AgentTenantId = AgentTenantId,
        };

    private static InAppNotificationRequestedIntegrationEvent[] InApp(NotificationDispatcherHarness harness) =>
        [.. harness.Publisher.Published.OfType<InAppNotificationRequestedIntegrationEvent>()];

    private sealed class NoOpCorrelationContext : ICorrelationContext
    {
        public string CorrelationId => "test";

        public IDisposable Push(string correlationId) => new Noop();

        public void Set(string correlationId) { }

        private sealed class Noop : IDisposable
        {
            public void Dispose() { }
        }
    }
}

using System.Net;
using System.Text;
using BuildingBlocks.Messaging.EmailIntegrationEvents;
using Microsoft.Extensions.Logging.Abstractions;
using TaxVision.Notification.Application.Abstractions;
using TaxVision.Notification.Application.Common;
using TaxVision.Notification.Infrastructure.Scribe;
using TaxVision.Notification.Tests.Lifecycle;
using TaxVision.Notification.Tests.TestDoubles;

namespace TaxVision.Notification.Tests;

/// <summary>
/// La política de remitente que declara Scribe viaja entera hasta el pedido a Postmaster (SCR-004): JSON del
/// render → <see cref="ScribeRenderedEmail"/> → <see cref="EmailDispatchRequest"/> → evento.
/// </summary>
public sealed class ScribeRenderedEmailExtensionsTests
{
    private static readonly Guid TenantId = Guid.NewGuid();

    [Fact]
    public async Task The_policy_survives_the_json_hop()
    {
        var client = new ScribeRenderClient(
            new HttpClient(
                new JsonHandler(
                    """{"subject":"S","html":"<p>H</p>","text":"H","dispatchScope":"System","senderPolicy":"SystemBranded"}"""
                )
            )
            {
                BaseAddress = new Uri("http://scribe.test/"),
            },
            new TokenAcquirer(),
            NullLogger<ScribeRenderClient>.Instance
        );

        var result = await client.RenderAsync("sig.invitation.v1", TenantId, new Dictionary<string, object?>());

        Assert.True(result.IsSuccess);
        Assert.Equal("SystemBranded", result.Value.SenderPolicy);
    }

    [Fact]
    public async Task Sender_policy_travels_to_the_dispatch_request_and_the_event()
    {
        var render = new ScribeRenderedEmail("S", "<p>H</p>", "H", [], EmailDispatchScope.System) with
        {
            SenderPolicy = "SystemBranded",
        };

        var request = render.ToDispatchRequest(
            TenantId,
            "client@example.com",
            "sig.invitation.v1",
            Guid.NewGuid(),
            "c"
        );
        var evt = await QueueAsync(request);

        Assert.Equal("SystemBranded", request.SenderPolicy);
        Assert.Equal("SystemBranded", evt.SenderPolicy);
    }

    [Fact]
    public async Task A_system_branded_email_carries_the_office_reply_to()
    {
        // Sale por el sistema con la marca de la oficina: las respuestas tienen que llegarle a la oficina.
        var render = new ScribeRenderedEmail("S", "<p>H</p>", "H", [], EmailDispatchScope.System) with
        {
            SenderPolicy = "SystemBranded",
        };

        var evt = await QueueAsync(
            render.ToDispatchRequest(TenantId, "client@example.com", "sig.invitation.v1", Guid.NewGuid(), "c")
        );

        Assert.Equal("owner@office.test", evt.ReplyTo);
    }

    private static async Task<NotificationsEmailSendRequestedIntegrationEvent> QueueAsync(EmailDispatchRequest request)
    {
        var publisher = new CapturingIntegrationEventPublisher();
        var gateway = new EventBasedEmailDispatchGateway(
            publisher,
            new RecordingNotificationLogs(),
            new CountingUnitOfWork(),
            TestDeliveryGates.Open(),
            NullLogger<EventBasedEmailDispatchGateway>.Instance,
            new OwnerReplyTo()
        );
        await gateway.QueueEmailAsync(request);
        return Assert.Single(publisher.Published.OfType<NotificationsEmailSendRequestedIntegrationEvent>());
    }

    private sealed class OwnerReplyTo : IOfficeReplyToResolver
    {
        public Task<string?> ResolveAsync(Guid tenantId, CancellationToken ct = default) =>
            Task.FromResult<string?>("owner@office.test");
    }

    private sealed class JsonHandler(string json) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) =>
            Task.FromResult(
                new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(json, Encoding.UTF8, "application/json"),
                }
            );
    }

    private sealed class TokenAcquirer : TaxVision.Notification.Application.Abstractions.IServiceTokenAcquirer
    {
        public Task<string?> GetTokenAsync(Guid tenantId, CancellationToken ct = default) =>
            Task.FromResult<string?>("token");
    }
}

using System.Text.Json;
using BuildingBlocks.Messaging.CampaignsIntegrationEvents;
using Xunit;

namespace TaxVision.BuildingBlocks.Tests.Messaging;

/// <summary>Campos nuevos del contrato de dispatch de campañas: opcionales y sin romper a quien no los manda.</summary>
public sealed class CampaignDispatchContractTests
{
    [Fact]
    public void An_old_dispatch_without_the_new_fields_still_deserializes()
    {
        const string json = """
            {"tenantId":"6f0c3b8e-1d2a-4c5b-9e7f-0a1b2c3d4e5f","campaignId":"6f0c3b8e-1d2a-4c5b-9e7f-0a1b2c3d4e50",
             "runId":"6f0c3b8e-1d2a-4c5b-9e7f-0a1b2c3d4e51","recipientId":"6f0c3b8e-1d2a-4c5b-9e7f-0a1b2c3d4e52",
             "attemptNo":1,"dispatchId":"d-1","channel":"Push","contactRef":"x"}
            """;

        var evt = JsonSerializer.Deserialize<CampaignDispatchRequestedIntegrationEvent>(
            json,
            new JsonSerializerOptions(JsonSerializerDefaults.Web)
        )!;

        Assert.Null(evt.RecipientKind);
        Assert.Null(evt.Purpose);
        Assert.Null(evt.ActionPath);
        Assert.Null(evt.CollapseKey);
        Assert.Null(evt.ExpiresAtUtc);
        Assert.Null(evt.InAppAction);
    }

    // Misma función en Campaigns y Notification: UUID v5 (RFC 4122) de RunId|CustomerId|InApp.
    [Fact]
    public void The_in_app_notice_id_is_a_stable_uuid_v5()
    {
        var run = Guid.Parse("11111111-1111-1111-1111-111111111111");
        var customer = Guid.Parse("22222222-2222-2222-2222-222222222222");

        var id = CampaignInAppNoticeId.For(run, customer);

        Assert.Equal(Guid.Parse("293ec0e8-3f61-567a-ba23-e171dc808cb0"), id);
        Assert.Equal(id, CampaignInAppNoticeId.For(run, customer));
        Assert.NotEqual(id, CampaignInAppNoticeId.For(Guid.NewGuid(), customer));
    }

    [Fact]
    public void The_result_reports_devices_only_when_known()
    {
        var result = new CampaignDispatchResultIntegrationEvent
        {
            TenantId = Guid.NewGuid(),
            CampaignId = Guid.NewGuid(),
            RunId = Guid.NewGuid(),
            DispatchId = "d-1",
            Outcome = "Accepted",
        };

        Assert.Null(result.DevicesAttempted);
        Assert.Null(result.DevicesAccepted);
    }

    [Fact]
    public void Push_personalization_fills_names_but_never_email_or_phone()
    {
        var rendered = CampaignPersonalization.RenderForPush(
            "Hi {{first_name}} ({{full_name}}) {{email}} {{phone}} {{last_name}}",
            "Ana Diaz"
        );

        Assert.Equal("Hi Ana (Ana Diaz) {{email}} {{phone}} {{last_name}}", rendered);
    }

    [Fact]
    public void Email_personalization_is_unchanged()
    {
        var rendered = CampaignPersonalization.Render("{{first_name}} {{phone}}", "Ana Diaz", "a@x.com", "+1809");

        Assert.Equal("Ana +1809", rendered);
    }
}

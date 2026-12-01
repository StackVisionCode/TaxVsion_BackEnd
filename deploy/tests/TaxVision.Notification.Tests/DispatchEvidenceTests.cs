using Microsoft.Extensions.Logging.Abstractions;
using TaxVision.Notification.Application.Abstractions;
using TaxVision.Notification.Application.Common;
using TaxVision.Notification.Domain.Notifications;
using TaxVision.Notification.Tests.Lifecycle;
using TaxVision.Notification.Tests.TestDoubles;

namespace TaxVision.Notification.Tests;

/// <summary>
/// SCR-PD (SCR-010): el registro del envío guarda la política, la versión de la marca y las variables NO sensibles
/// que devolvió Scribe (acotadas). Nunca las variables crudas del consumer, que pueden llevar enlaces con token.
/// </summary>
public sealed class DispatchEvidenceTests
{
    [Fact]
    public async Task Policy_and_brand_version_are_recorded()
    {
        var render = new ScribeRenderedEmail("S", "<p>H</p>", "H", [], EmailDispatchScope.System) with
        {
            SenderPolicy = "SystemBranded",
            BrandVersion = 3,
            EvidenceVariables = new Dictionary<string, string> { ["invoice_number"] = "INV-7" },
        };

        var log = await QueueAsync(render.ToDispatchRequest(Guid.NewGuid(), "c@example.com", "k", Guid.NewGuid(), "c"));

        Assert.Equal("SystemBranded", log.SenderPolicy);
        Assert.Equal(3, log.BrandVersion);
        Assert.Contains("INV-7", log.RenderedVariables);
    }

    [Fact]
    public async Task Sensitive_variables_are_never_stored()
    {
        // Las variables crudas del consumer (con el enlace) no son evidencia: solo lo que Scribe declaró no sensible.
        var request = new ScribeRenderedEmail("S", "<p>H</p>", "H").ToDispatchRequest(
            Guid.NewGuid(),
            "c@example.com",
            "auth.password_reset",
            Guid.NewGuid(),
            "c"
        ) with
        {
            TemplateVariables = new Dictionary<string, object> { ["reset_link"] = "https://x/reset?token=secret" },
        };

        var log = await QueueAsync(request);

        Assert.Null(log.RenderedVariables);
    }

    [Fact]
    public async Task Evidence_is_capped_in_size()
    {
        var big = Enumerable.Range(0, 100).ToDictionary(i => $"var_{i}", _ => new string('x', 150));
        var render = new ScribeRenderedEmail("S", "<p>H</p>", "H") with { EvidenceVariables = big };

        var log = await QueueAsync(render.ToDispatchRequest(Guid.NewGuid(), "c@example.com", "k", Guid.NewGuid(), "c"));

        Assert.True(log.RenderedVariables!.Length <= NotificationLog.MaxRenderedVariablesLength);
    }

    private static async Task<NotificationLog> QueueAsync(EmailDispatchRequest request)
    {
        var logs = new RecordingNotificationLogs();
        var gateway = new EventBasedEmailDispatchGateway(
            new CapturingIntegrationEventPublisher(),
            logs,
            new CountingUnitOfWork(),
            TestDeliveryGates.Open(),
            NullLogger<EventBasedEmailDispatchGateway>.Instance
        );
        await gateway.QueueEmailAsync(request);
        return Assert.Single(logs.Logs);
    }
}

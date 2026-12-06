using System.Reflection;
using System.Text.Json;
using BuildingBlocks.Authorization;
using BuildingBlocks.Web.ActorTypeAuthorization;
using Microsoft.AspNetCore.Mvc;
using TaxVision.Campaigns.Api.Controllers;
using TaxVision.Campaigns.Application.ChannelControl;
using TaxVision.Campaigns.Application.ChannelControl.Queries;
using TaxVision.Campaigns.Domain.Campaigns;
using TaxVision.Campaigns.Domain.ChannelControl;
using TaxVision.Campaigns.Tests.Fakes;

namespace TaxVision.Campaigns.Tests.Application;

/// <summary>
/// V2-F8-L08 (C H-15): la plataforma lista, de todas las oficinas, los canales Push o In-App restringidos hoy. Una
/// restricción temporal vencida o un canal recuperado no aparecen.
/// </summary>
public sealed class ChannelControlsListTests
{
    private static readonly DateTime Now = new(2026, 12, 4, 12, 0, 0, DateTimeKind.Utc);
    private const string PrivateNote = "Office owner called; internal note";

    private static ChannelControlReason Reason(string code) => ChannelControlReason.Create(code, PrivateNote).Value;

    private static ChannelControlActor Admin => ChannelControlActor.PlatformAdmin(Guid.NewGuid());

    [Fact]
    public async Task Returns_active_blocks()
    {
        var controls = new FakeCampaignChannelControlRepository();
        var suspended = Open(controls, CampaignChannel.Push);
        suspended.SuspendForAbuse(Reason("abuse"), Admin, Now.AddDays(-2));
        var throttled = Open(controls, CampaignChannel.InApp);
        throttled.Throttle(Reason("spike"), Now.AddHours(6), Admin, Now.AddHours(-1));
        var disabled = Open(controls, CampaignChannel.Push);
        disabled.DisableAdministratively(Reason("office_request"), Admin, Now.AddDays(-1));
        var expired = Open(controls, CampaignChannel.Push);
        expired.Throttle(Reason("spike"), Now.AddHours(-1), Admin, Now.AddDays(-1));
        var recovered = Open(controls, CampaignChannel.InApp);
        recovered.SuspendForAbuse(Reason("abuse"), Admin, Now.AddDays(-3));
        recovered.Recover(Reason("reviewed"), Admin, Now.AddDays(-1));
        Open(controls, CampaignChannel.Push);

        var blocks = await ListActiveChannelBlocksHandler.Handle(
            new ListActiveChannelBlocksQuery(),
            controls,
            new FixedClock(Now),
            CancellationToken.None
        );

        Assert.Equal(
            [throttled.TenantId, disabled.TenantId, suspended.TenantId],
            blocks.Select(b => b.TenantId).ToArray()
        );
        var throttledRow = blocks[0];
        Assert.Equal(
            ("InApp", "TemporarilyThrottled", "spike"),
            (throttledRow.Channel, throttledRow.State, throttledRow.ReasonCode)
        );
        Assert.Equal(Now.AddHours(6), throttledRow.BlockedUntilUtc);
        Assert.DoesNotContain(PrivateNote, JsonSerializer.Serialize(blocks));
    }

    [Fact]
    public void The_list_has_no_free_text() =>
        Assert.DoesNotContain(typeof(ActiveChannelBlockItem).GetProperties(), p => p.Name.Contains("Note"));

    [Fact]
    public void The_list_requires_config_read_and_lives_under_campaigns_admin()
    {
        var controller = typeof(CampaignChannelBlocksAdminController);
        var action = controller.GetMethod(nameof(CampaignChannelBlocksAdminController.List))!;

        Assert.StartsWith(
            "campaigns/admin/",
            controller.GetCustomAttribute<RouteAttribute>()!.Template,
            StringComparison.Ordinal
        );
        Assert.Equal(
            [PlatformPermissions.ConfigRead],
            controller
                .GetCustomAttributes<HasPermissionAttribute>()
                .Concat(action.GetCustomAttributes<HasPermissionAttribute>())
                .Select(a => a.Policy![HasPermissionAttribute.PolicyPrefix.Length..])
                .ToArray()
        );
    }

    private static CampaignChannelControl Open(FakeCampaignChannelControlRepository controls, CampaignChannel channel)
    {
        var control = CampaignChannelControl.Open(Guid.NewGuid(), channel, Now.AddDays(-10)).Value;
        controls.Controls.Add(control);
        return control;
    }
}

using TaxVision.Campaigns.Domain.Campaigns;
using TaxVision.Campaigns.Domain.ChannelControl;
using TaxVision.Campaigns.Infrastructure.Persistence.Repositories;

namespace TaxVision.Campaigns.Tests.Integration;

/// <summary>V2-F8-L08 en SQL Server: la lista de plataforma lee los canales restringidos de todas las oficinas.</summary>
public sealed class ChannelControlsListIntegrationTests : IAsyncLifetime
{
    private static readonly DateTime Now = new(2026, 12, 4, 12, 0, 0, DateTimeKind.Utc);
    private readonly Guid _suspendedTenant = Guid.NewGuid();
    private readonly Guid _availableTenant = Guid.NewGuid();

    public Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync()
    {
        await CampaignsTestDatabase.DeleteTenantAsync(_suspendedTenant);
        await CampaignsTestDatabase.DeleteTenantAsync(_availableTenant);
    }

    [Fact]
    public async Task Restricted_controls_of_every_office_are_listed()
    {
        var reason = ChannelControlReason.Create("abuse", null).Value;
        var suspended = CampaignChannelControl.Open(_suspendedTenant, CampaignChannel.Push, Now).Value;
        suspended.SuspendForAbuse(reason, ChannelControlActor.System, Now);
        var available = CampaignChannelControl.Open(_availableTenant, CampaignChannel.InApp, Now).Value;

        await using (var seed = CampaignsTestDatabase.NewContext(_suspendedTenant))
        {
            seed.CampaignChannelControls.AddRange(suspended, available);
            await seed.SaveChangesAsync();
        }

        // Contexto de otra oficina: la consulta de plataforma no depende del filtro por tenant.
        await using var db = CampaignsTestDatabase.NewContext(Guid.NewGuid());
        var restricted = await new CampaignChannelControlRepository(db).ListRestrictedAsync(CancellationToken.None);

        Assert.Contains(restricted, c => c.TenantId == _suspendedTenant && c.Channel == CampaignChannel.Push);
        Assert.DoesNotContain(restricted, c => c.TenantId == _availableTenant);
    }
}

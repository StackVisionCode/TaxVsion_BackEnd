using System.Data.Common;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using BuildingBlocks.Tenancy;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using TaxVision.Notification.Application.Campaigns.Reachability;
using TaxVision.Notification.Domain.Notifications;
using TaxVision.Notification.Domain.Preferences;
using TaxVision.Notification.Domain.Recipients;
using TaxVision.Notification.Infrastructure.Persistence;
using TaxVision.Notification.Infrastructure.Persistence.Repositories;
using Xunit;

namespace TaxVision.Notification.Tests.Integration;

/// <summary>
/// Alcanzabilidad de campaña contra Notification.Api y SQL Server reales: la oficina sale del token de servicio, otra
/// oficina no ve a los clientes de esta y el lote se lee con una sola consulta.
/// </summary>
public sealed class CampaignReachabilityIntegrationTests(NotificationApiFactory factory)
    : IClassFixture<NotificationApiFactory>
{
    private const string Url = "/internal/notifications/campaign-reachability";

    [Fact]
    public async Task Only_the_office_of_the_token_sees_its_clients()
    {
        var tenantId = Guid.NewGuid();
        var customerId = await SeedReachableClientAsync(tenantId);

        var own = await PostAsync(JwtTestTokenFactory.MintService(factory, tenantId), customerId);
        var other = await PostAsync(JwtTestTokenFactory.MintService(factory, Guid.NewGuid()), customerId);

        Assert.Equal(HttpStatusCode.OK, own.StatusCode);
        var ownClient = Assert.Single((await own.Content.ReadFromJsonAsync<CampaignReachabilityResponse>())!.Customers);
        Assert.True(ownClient.Push.Reachable && ownClient.InApp.Reachable);
        var otherClient = Assert.Single(
            (await other.Content.ReadFromJsonAsync<CampaignReachabilityResponse>())!.Customers
        );
        Assert.Equal(("no_portal_account", "no_portal_account"), (otherClient.Push.Reason, otherClient.InApp.Reason));
    }

    [Fact]
    public async Task A_user_token_cannot_ask()
    {
        var tenantId = Guid.NewGuid();

        var response = await PostAsync(JwtTestTokenFactory.Mint(factory, tenantId, Guid.NewGuid()), Guid.NewGuid());

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Fact]
    public async Task The_batch_is_read_with_one_query()
    {
        var tenantId = Guid.NewGuid();
        var reachable = await SeedReachableClientAsync(tenantId);
        var commands = new CommandCounter();
        await using var db = new NotificationDbContext(
            new DbContextOptionsBuilder<NotificationDbContext>()
                .UseSqlServer(NotificationIntegrationDatabase.ConnectionString)
                .AddInterceptors(commands)
                .Options,
            new NoTenant()
        );

        var facts = await new CampaignReachabilityReader(db).ReadAsync(
            tenantId,
            [reachable, Guid.NewGuid(), Guid.NewGuid()],
            NotificationCategory.OfficeUpdates,
            DateTime.UtcNow.AddDays(-30),
            CancellationToken.None
        );

        Assert.Equal(1, commands.Count);
        var client = Assert.Single(facts);
        Assert.Equal((reachable, 1, 0), (client.CustomerId, client.FreshWebDevices, client.FreshMobileDevices));
    }

    private async Task<HttpResponseMessage> PostAsync(string token, Guid customerId)
    {
        var client = factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return await client.PostAsJsonAsync(
            Url,
            new
            {
                customerIds = new[] { customerId },
                purpose = "OfficeUpdate",
                deviceMaxIdleDays = 30,
            }
        );
    }

    private static async Task<Guid> SeedReachableClientAsync(Guid tenantId)
    {
        var customerId = Guid.NewGuid();
        var projection = CustomerPortalAccountProjection.Create(tenantId, customerId, Guid.NewGuid());
        await using var db = new NotificationDbContext(
            new DbContextOptionsBuilder<NotificationDbContext>()
                .UseSqlServer(NotificationIntegrationDatabase.ConnectionString)
                .Options,
            new NoTenant()
        );
        db.CustomerPortalAccountProjections.Add(projection);
        db.PushDeviceTokens.Add(
            PushDeviceToken
                .Register(tenantId, projection.UserId, PushPlatform.Web, $"tok-{Guid.NewGuid():N}", null)
                .Value
        );
        await db.SaveChangesAsync();
        return customerId;
    }

    private sealed class CommandCounter : DbCommandInterceptor
    {
        public int Count { get; private set; }

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command,
            CommandEventData eventData,
            InterceptionResult<DbDataReader> result,
            CancellationToken cancellationToken = default
        )
        {
            Count++;
            return base.ReaderExecutingAsync(command, eventData, result, cancellationToken);
        }
    }

    private sealed class NoTenant : ITenantContext
    {
        public Guid TenantId => Guid.Empty;
        public bool HasTenant => false;

        public void SetTenant(Guid id) { }
    }
}

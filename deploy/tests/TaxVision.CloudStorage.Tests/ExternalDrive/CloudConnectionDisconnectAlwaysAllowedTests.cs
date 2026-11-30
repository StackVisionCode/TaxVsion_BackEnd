using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using TaxVision.CloudStorage.Domain.Providers;
using TaxVision.CloudStorage.Infrastructure.Storage;
using TaxVision.CloudStorage.Tests.Storage;

namespace TaxVision.CloudStorage.Tests.ExternalDrive;

/// <summary>
/// Desconectar es una operación de salida: funciona sin el derecho y con la suscripción suspendida, revoca en el
/// proveedor cuando se puede, borra la credencial y deja auditoría con el usuario.
/// </summary>
public sealed class CloudConnectionDisconnectAlwaysAllowedTests
{
    private static readonly Guid Tenant = Guid.NewGuid();

    [Theory]
    [InlineData(CloudProviderIds.GoogleDrive)]
    [InlineData(CloudProviderIds.OneDrive)]
    [InlineData(CloudProviderIds.Dropbox)]
    public async Task A_suspended_connection_of_an_office_without_access_can_be_disconnected(string provider)
    {
        await using var db = ExternalDriveTestKit.NewDb();
        var connection = await ExternalDriveTestKit.ConnectAsync(db, Tenant, provider);
        connection.Suspend(CloudConnectionStateReason.SubscriptionSuspended, "system", DateTime.UtcNow);
        await db.SaveChangesAsync();
        await ExternalDriveTestKit.DenyAsync(db, Tenant, CloudConnectionStateReason.SubscriptionSuspended);
        var revoker = new FakeTokenRevoker();
        await using var services = ExternalDriveTestKit.Services(db, new ScriptedHttpHandler(), revoker);
        var user = Guid.NewGuid();

        await Disconnect(services, provider, user);

        Assert.Empty(await db.CloudConnections.IgnoreQueryFilters().ToListAsync());
        Assert.Equal([provider], revoker.Calls);
        var audit = await db.CloudConnectionAuditEntries.IgnoreQueryFilters().SingleAsync();
        Assert.Equal(CloudConnectionState.Disconnected, audit.ToState);
        Assert.Equal(CloudConnectionStateReason.UserRequested, audit.Reason);
        Assert.Equal(user.ToString(), audit.Actor);
    }

    [Fact]
    public async Task Disconnecting_without_a_connection_does_nothing()
    {
        await using var db = ExternalDriveTestKit.NewDb();
        await using var services = ExternalDriveTestKit.Services(db, new ScriptedHttpHandler());

        await Disconnect(services, CloudProviderIds.Dropbox, Guid.NewGuid());

        Assert.Empty(await db.CloudConnectionAuditEntries.IgnoreQueryFilters().ToListAsync());
    }

    private static Task Disconnect(IServiceProvider services, string provider, Guid user) =>
        provider switch
        {
            CloudProviderIds.GoogleDrive => ActivatorUtilities
                .CreateInstance<GoogleDriveConnectionService>(services)
                .DisconnectAsync(Tenant, user, CancellationToken.None),
            CloudProviderIds.OneDrive => ActivatorUtilities
                .CreateInstance<OneDriveConnectionService>(services)
                .DisconnectAsync(Tenant, user, CancellationToken.None),
            _ => ActivatorUtilities
                .CreateInstance<DropboxConnectionService>(services)
                .DisconnectAsync(Tenant, user, CancellationToken.None),
        };
}

using TaxVision.Notification.Domain.Notifications;
using TaxVision.Notification.Infrastructure.Persistence.Repositories;

namespace TaxVision.Notification.Tests.Integration;

/// <summary>Un token VoIP solo sale en la consulta de llamadas: cualquier otro push haría que iOS cierre la app.</summary>
public sealed class CallDeviceQueriesTests : IAsyncLifetime
{
    private readonly NotificationTempDatabase _database = new("notcall_");
    private readonly Guid _tenant = Guid.NewGuid();
    private readonly Guid _user = Guid.NewGuid();

    public Task InitializeAsync() => _database.CreateAsync();

    public async Task DisposeAsync() => await _database.DisposeAsync();

    [Fact]
    public async Task Normal_and_call_queries_split_the_devices()
    {
        await using (var db = _database.NewContext())
        {
            db.PushDeviceTokens.AddRange(
                Device(PushPlatform.Fcm, "old-app"),
                Device(PushPlatform.Fcm, "new-app", ringsCalls: true),
                Device(PushPlatform.Web, "browser"),
                Device(PushPlatform.Apns, "iphone", ringsCalls: true),
                Device(PushPlatform.ApnsVoip, "a1b2")
            );
            await db.SaveChangesAsync();
        }

        await using var read = _database.NewContext();
        var repository = new PushDeviceTokenRepository(read);

        Assert.Equal(
            ["browser", "iphone", "new-app", "old-app"],
            Tokens(await repository.ListActiveForUserAsync(_tenant, _user))
        );
        Assert.Equal(["a1b2", "new-app"], Tokens(await repository.ListRingingAsync(_tenant, _user)));
    }

    private static IEnumerable<string> Tokens(IEnumerable<PushDeviceToken> devices) =>
        devices.Select(d => d.Token).Order(StringComparer.Ordinal);

    private PushDeviceToken Device(PushPlatform platform, string token, bool ringsCalls = false) =>
        PushDeviceToken.Register(_tenant, _user, platform, token, deviceId: null, ringsCalls: ringsCalls).Value;
}

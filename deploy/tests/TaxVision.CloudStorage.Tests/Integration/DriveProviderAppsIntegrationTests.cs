using BuildingBlocks.Infrastructure.Security;
using BuildingBlocks.Persistence;
using BuildingBlocks.Security;
using BuildingBlocks.Tenancy;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using TaxVision.CloudStorage.Application.Platform;
using TaxVision.CloudStorage.Application.Platform.Providers;
using TaxVision.CloudStorage.Domain.Providers;
using TaxVision.CloudStorage.Infrastructure.Persistence;
using TaxVision.CloudStorage.Infrastructure.Persistence.Queries;
using TaxVision.CloudStorage.Infrastructure.Persistence.Repositories;
using TaxVision.CloudStorage.Infrastructure.Storage;
using TaxVision.CloudStorage.Infrastructure.Storage.ProviderApps;
using TaxVision.CloudStorage.Tests.Application;
using TaxVision.CloudStorage.Tests.ExternalDrive;
using TaxVision.CloudStorage.Tests.TestDoubles;

namespace TaxVision.CloudStorage.Tests.Integration;

/// <summary>Copia inicial, cambio de app e historial de drives contra SQL real, en base temporal.</summary>
public sealed class DriveProviderAppsIntegrationTests : IAsyncLifetime
{
    private const string OldKey = "oldappkey123456";
    private const string NewKey = "newappkey123456";

    private readonly Guid _tenant = Guid.NewGuid();
    private readonly AesGcmSecretProtector _protector = new(new byte[32]);

    public Task InitializeAsync() => ClearAsync();

    public Task DisposeAsync() => ClearAsync();

    [Fact(Timeout = 120_000)]
    public async Task Configuration_is_copied_once_and_the_existing_drives_are_tagged_with_it()
    {
        await AddAsync(Connect(clientId: null));
        await using var services = Services();
        await Service(services, OldKey, "env-secret-0001").SeedAsync(CloudProviderIds.Dropbox, CancellationToken.None);

        await using (var db = NewContext())
        {
            var app = Assert.Single(await db.DriveProviderApps.AsNoTracking().ToListAsync());
            Assert.Equal("env-secret-0001", SecretOf(app));
            Assert.Equal(OldKey, (await ConnectionAsync(db)).ClientId);
            // La base es compartida: otras pruebas pueden tener drives a la vez.
            var drives = await new DriveProviderAppRepository(db).CountDrivesAsync(CancellationToken.None);
            Assert.True(drives[(CloudProviderIds.Dropbox, OldKey)] >= 1);
        }

        // Otro arranque con otra app en las variables: manda lo guardado.
        await Service(services, NewKey, "env-secret-0002").SeedAsync(CloudProviderIds.Dropbox, CancellationToken.None);
        await using var check = NewContext();
        Assert.Equal(OldKey, Assert.Single(await check.DriveProviderApps.AsNoTracking().ToListAsync()).ClientId);
    }

    [Fact(Timeout = 120_000)]
    public async Task Changing_the_app_back_and_forth_keeps_one_current_and_never_touches_the_drives()
    {
        await AddAsync(Connect(OldKey));
        Assert.True((await SaveAsync(OldKey, confirmed: false)).IsSuccess);
        Assert.True((await SaveAsync(NewKey)).IsSuccess);
        Assert.True((await SaveAsync(OldKey)).IsSuccess);
        Assert.True((await SaveAsync(NewKey)).IsSuccess);

        await using var db = NewContext();
        var apps = await db.DriveProviderApps.AsNoTracking().ToListAsync();
        Assert.Equal(2, apps.Count);
        Assert.Equal(NewKey, Assert.Single(apps, app => app.Status == DriveProviderAppStatus.Current).ClientId);
        var connection = await ConnectionAsync(db);
        Assert.Equal(CloudConnectionState.Active, connection.State);
        Assert.Equal("protected-refresh", connection.ProtectedRefreshToken);
        Assert.Equal(OldKey, connection.ClientId);
    }

    [Fact(Timeout = 120_000)]
    public async Task The_history_outlives_the_connection_and_never_shows_the_address()
    {
        var user = Guid.NewGuid();
        var connection = Connect(OldKey, user);
        await AddAsync(connection, CloudConnectionAuditEntry.ForConnect(connection, user.ToString()));
        await using (var db = NewContext())
        {
            var stored = await db.CloudConnections.IgnoreQueryFilters().SingleAsync(x => x.TenantId == _tenant);
            db.CloudConnectionAuditEntries.Add(stored.Disconnect(user.ToString(), DateTime.UtcNow.AddHours(1)).Value);
            db.CloudConnections.Remove(stored);
            await db.SaveChangesAsync();
        }

        await using var check = NewContext();
        var reader = new ConnectedDrivesReader(check);
        var filter = new ConnectedDriveFilter(_tenant, null, null, null, null);
        var list = await reader.ListAsync(filter, 1, 25, CancellationToken.None);

        Assert.Equal(new ConnectedDriveTotals(0, 0, 1), list.Totals);
        var drive = Assert.Single(list.Items);
        Assert.Equal("o***@firm.com", drive.MaskedAccount);
        Assert.Equal(user, drive.ConnectedByUserId);
        Assert.Equal(nameof(ConnectedDriveSituation.Disconnected), drive.Situation);
        Assert.Equal(connection.ConnectedAtUtc, drive.ConnectedAtUtc!.Value, TimeSpan.FromSeconds(1));
        Assert.Equal(2, drive.ChangeCount);

        var connected = filter with { Situation = ConnectedDriveSituation.Connected };
        Assert.Empty((await reader.ListAsync(connected, 1, 25, CancellationToken.None)).Items);
        var later = filter with { ChangedFromUtc = DateTime.UtcNow.AddHours(2) };
        Assert.Empty((await reader.ListAsync(later, 1, 25, CancellationToken.None)).Items);

        var history = await reader.ReadHistoryAsync(_tenant, CloudProviderIds.Dropbox, 200, CancellationToken.None);
        Assert.Equal(["Disconnected", "Active"], history.Entries.Select(entry => entry.State));
        Assert.All(history.Entries, entry => Assert.Equal(user, entry.ActorUserId));
    }

    private TenantCloudConnection Connect(string? clientId, Guid? user = null) =>
        TenantCloudConnection.Connect(
            _tenant,
            CloudProviderIds.Dropbox,
            "office@firm.com",
            "protected-refresh",
            user,
            clientId: clientId
        );

    private Task<TenantCloudConnection> ConnectionAsync(CloudStorageDbContext db) =>
        db.CloudConnections.IgnoreQueryFilters().AsNoTracking().SingleAsync(x => x.TenantId == _tenant);

    private static async Task AddAsync(params object[] rows)
    {
        await using var db = NewContext();
        db.AddRange(rows);
        await db.SaveChangesAsync();
    }

    private async Task<BuildingBlocks.Results.Result<DriveProviderAppsResponse>> SaveAsync(
        string clientId,
        bool confirmed = true
    )
    {
        await using var db = NewContext();
        return await SaveDriveProviderAppHandler.Handle(
            new SaveDriveProviderAppCommand(
                CloudProviderIds.Dropbox,
                DriveApps.Values(clientId, "secret-abcd1234"),
                "Changing the Dropbox app",
                confirmed,
                OperatorStamps.OperatorId,
                OperatorStamps.Operator
            ),
            new DriveProviderAppRepository(db),
            _protector,
            new FakeDriveProviderAppTester(new DriveProviderConnectionCheck(DriveProviderConnectionOutcome.Succeeded)),
            new FakeDriveProviderUrls(),
            db,
            new FakeMessageBus(),
            new FakeSystemClock(DateTime.UtcNow),
            CancellationToken.None
        );
    }

    private ServiceProvider Services() =>
        new ServiceCollection()
            .AddScoped(_ => NewContext())
            .AddScoped<IUnitOfWork>(sp => sp.GetRequiredService<CloudStorageDbContext>())
            .AddScoped<IDriveProviderAppRepository, DriveProviderAppRepository>()
            .AddSingleton<ISecretProtector>(_protector)
            .BuildServiceProvider();

    private static DriveProviderAppsService Service(ServiceProvider services, string clientId, string secret)
    {
        var scopes = services.GetRequiredService<IServiceScopeFactory>();
        var cache = new DriveProviderAppsCache(
            scopes,
            Options.Create(new GoogleDriveOptions()),
            Options.Create(new OneDriveOptions()),
            Options.Create(new DropboxOptions { ClientId = clientId, ClientSecret = secret }),
            TimeProvider.System,
            NullLogger<DriveProviderAppsCache>.Instance
        );
        return new DriveProviderAppsService(
            scopes,
            cache,
            TimeProvider.System,
            NullLogger<DriveProviderAppsService>.Instance
        );
    }

    private string SecretOf(DriveProviderApp app)
    {
        Assert.True(_protector.TryUnprotect(app.ProtectedClientSecret, out var secret, out _));
        return secret;
    }

    private async Task ClearAsync()
    {
        await using var db = NewContext();
        await db.DriveProviderApps.ExecuteDeleteAsync();
        await db.CloudConnections.IgnoreQueryFilters().Where(x => x.TenantId == _tenant).ExecuteDeleteAsync();
        await db
            .CloudConnectionAuditEntries.IgnoreQueryFilters()
            .Where(x => x.TenantId == _tenant)
            .ExecuteDeleteAsync();
    }

    private static CloudStorageDbContext NewContext() =>
        new(
            new DbContextOptionsBuilder<CloudStorageDbContext>()
                .UseSqlServer(CloudStorageIntegrationDatabase.ConnectionString)
                .Options,
            new NoTenant()
        );

    private sealed class NoTenant : ITenantContext
    {
        public Guid TenantId => Guid.Empty;
        public bool HasTenant => false;

        public void SetTenant(Guid id) { }
    }
}

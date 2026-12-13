using System.Security.Cryptography;
using BuildingBlocks.Infrastructure.Security;
using BuildingBlocks.Persistence;
using BuildingBlocks.Tenancy;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using TaxVision.Connectors.Application.Platform.Providers;
using TaxVision.Connectors.Domain.Providers;
using TaxVision.Connectors.Domain.Shared;
using TaxVision.Connectors.Infrastructure.Locking;
using TaxVision.Connectors.Infrastructure.Persistence;
using TaxVision.Connectors.Infrastructure.Persistence.Repositories;
using TaxVision.Connectors.Infrastructure.Providers.OAuth;
using TaxVision.Connectors.Infrastructure.Providers.Platform;
using TaxVision.Connectors.Infrastructure.Providers.Watch;
using TaxVision.Connectors.Infrastructure.Security;
using TaxVision.Connectors.Tests.ProviderApps;

namespace TaxVision.Connectors.Tests.Integration;

/// <summary>Copia inicial desde la configuración y cambio de app contra SQL real, en base temporal.</summary>
[Collection(ConnectorsJobHost.Collection)]
public sealed class MailProviderAppsIntegrationTests : IAsyncLifetime
{
    private readonly string _key = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));

    public Task InitializeAsync() => ClearAsync();

    public Task DisposeAsync() => ClearAsync();

    [Fact(Timeout = 120_000)]
    public async Task Configuration_is_copied_once_encrypted_and_never_overwrites_a_saved_app()
    {
        await using var services = Services();
        await Service(services, "env-secret-0001").SeedAsync(CancellationToken.None);

        await using (var db = NewContext())
        {
            var apps = await db.MailProviderApps.AsNoTracking().ToListAsync();
            Assert.Equal(2, apps.Count);
            Assert.All(apps, app => Assert.Equal(MailProviderAppStatus.Current, app.Status));
            var google = apps.Single(app => app.Provider == ProviderCode.Gmail);
            Assert.Equal("env-secret-0001", Protector().Unprotect(google.ClientSecret));
            Assert.Equal("projects/env/topics/gmail-push", google.PushTopic);
            // El mismo valor que ya devuelven las subscriptions vivas.
            var microsoft = apps.Single(app => app.Provider == ProviderCode.Graph);
            Assert.Equal("env-client-state", Protector().Unprotect(microsoft.NotificationSecret!));
        }

        // Otro arranque con otro secreto en las variables: manda lo guardado.
        await Service(services, "env-secret-0002").SeedAsync(CancellationToken.None);
        await using var check = NewContext();
        var after = await check.MailProviderApps.AsNoTracking().SingleAsync(a => a.Provider == ProviderCode.Gmail);
        Assert.Equal("env-secret-0001", Protector().Unprotect(after.ClientSecret));
        Assert.Equal(2, await check.MailProviderApps.CountAsync());
    }

    [Fact(Timeout = 120_000)]
    public async Task Switching_back_and_forth_keeps_a_single_current_app()
    {
        var protector = Protector();
        await using (var db = NewContext())
        {
            db.MailProviderApps.Add(NewApp(null, MailApps.GoogleId, protector));
            await db.SaveChangesAsync();
        }

        await ReplaceAsync(MailApps.NewGoogleId, protector);
        await ReplaceAsync(MailApps.GoogleId, protector);
        await ReplaceAsync(MailApps.NewGoogleId, protector);

        await using var check = NewContext();
        var apps = await check.MailProviderApps.AsNoTracking().ToListAsync();
        Assert.Equal(2, apps.Count);
        Assert.Equal(
            MailApps.NewGoogleId,
            Assert.Single(apps, app => app.Status == MailProviderAppStatus.Current).ClientId
        );
    }

    private static async Task ReplaceAsync(string clientId, EncryptedSecretProtector protector)
    {
        await using var db = NewContext();
        var apps = await db.MailProviderApps.ToListAsync();
        var current = apps.Single(app => app.Status == MailProviderAppStatus.Current);
        var change = MailProviderApp
            .Prepare(current, ProviderCode.Gmail, MailApps.GoogleValues(clientId, "secret-abcd1234"))
            .Value;
        // Igual que el guardado de la consola: primero se retira la vigente.
        current.Retire(null, DateTime.UtcNow);
        await db.SaveChangesAsync();
        if (apps.FirstOrDefault(app => app.Is(clientId)) is { } known)
            known.Apply(change, protector, null, DateTime.UtcNow);
        else
            db.MailProviderApps.Add(MailProviderApp.Register(change, null, protector, null, DateTime.UtcNow));
        await db.SaveChangesAsync();
    }

    private static MailProviderApp NewApp(
        MailProviderApp? current,
        string clientId,
        EncryptedSecretProtector protector
    ) =>
        MailProviderApp.Register(
            MailProviderApp
                .Prepare(current, ProviderCode.Gmail, MailApps.GoogleValues(clientId, "secret-abcd1234"))
                .Value,
            null,
            protector,
            null,
            DateTime.UtcNow
        );

    private static ServiceProvider Services() =>
        new ServiceCollection()
            .AddScoped(_ => NewContext())
            .AddScoped<IUnitOfWork>(sp => sp.GetRequiredService<ConnectorsDbContext>())
            .AddScoped<IMailProviderAppRepository, MailProviderAppRepository>()
            .BuildServiceProvider();

    private MailProviderAppsService Service(ServiceProvider services, string googleSecret)
    {
        var scopes = services.GetRequiredService<IServiceScopeFactory>();
        var cache = new MailProviderAppsCache(
            scopes,
            Protector(),
            Options.Create(new GoogleOAuthOptions { ClientId = MailApps.GoogleId, ClientSecret = googleSecret }),
            Options.Create(
                new MicrosoftOAuthOptions { ClientId = MailApps.MicrosoftId, ClientSecret = "microsoft-secret" }
            ),
            Options.Create(new GmailWatchOptions { TopicName = "projects/env/topics/gmail-push" }),
            Options.Create(new GmailPushWebhookOptions()),
            Options.Create(new GraphWatchOptions { ClientState = "env-client-state" }),
            TimeProvider.System,
            NullLogger<MailProviderAppsCache>.Instance
        );
        return new MailProviderAppsService(
            scopes,
            cache,
            Protector(),
            new NoOpDistributedLock(),
            TimeProvider.System,
            NullLogger<MailProviderAppsService>.Instance
        );
    }

    private EncryptedSecretProtector Protector() =>
        new(
            new AesGcmRotatingSecretProtector(
                Options.Create(new RotatingSecretProtectionOptions { MasterKey = _key, MasterKeyVersion = 1 })
            )
        );

    private static async Task ClearAsync()
    {
        await using var db = NewContext();
        await db.MailProviderApps.ExecuteDeleteAsync();
    }

    private static ConnectorsDbContext NewContext() =>
        new(
            new DbContextOptionsBuilder<ConnectorsDbContext>()
                .UseSqlServer(ConnectorsIntegrationDatabase.ConnectionString)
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

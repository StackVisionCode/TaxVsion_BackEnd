using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using TaxVision.Connectors.Application.Platform.Providers;
using TaxVision.Connectors.Domain.Providers;
using TaxVision.Connectors.Domain.Shared;
using TaxVision.Connectors.Infrastructure.Providers.OAuth;
using TaxVision.Connectors.Infrastructure.Providers.Platform;
using TaxVision.Connectors.Infrastructure.Providers.Watch;
using TaxVision.Connectors.Tests.OAuth;

namespace TaxVision.Connectors.Tests.ProviderApps;

/// <summary>Con qué app trabaja el servicio: la guardada, la de la configuración o ninguna.</summary>
public sealed class MailProviderAppsCacheTests
{
    private readonly FakeMailProviderAppRepository _repository = new();
    private readonly FakeEncryptedSecretProtector _protector = new();

    [Fact]
    public async Task Without_stored_apps_the_configuration_is_used()
    {
        var cache = NewCache();
        await cache.ReloadAsync(CancellationToken.None);

        Assert.Equal(MailApps.GoogleId, cache.Current(ProviderCode.Gmail).Value.ClientId);
        Assert.Equal("MailProviderApp.NotConfigured", cache.Current(ProviderCode.Graph).Error.Code);
    }

    [Fact]
    public async Task New_connections_use_the_stored_app_and_old_mailboxes_keep_theirs()
    {
        var old = Store(MailApps.GoogleId);
        old.Retire(null, DateTime.UtcNow);
        Store(MailApps.NewGoogleId);
        var cache = NewCache(configuredClientId: "");
        await cache.ReloadAsync(CancellationToken.None);

        Assert.Equal(MailApps.NewGoogleId, cache.Current(ProviderCode.Gmail).Value.ClientId);
        var previous = await cache.FindAsync(ProviderCode.Gmail, MailApps.GoogleId, CancellationToken.None);
        Assert.Equal(MailApps.GoogleId, previous.Value.ClientId);
        Assert.Equal(2, cache.All(ProviderCode.Gmail).Count);
    }

    [Fact]
    public async Task An_app_saved_by_another_replica_is_found_by_reading_again()
    {
        var cache = NewCache(configuredClientId: "");
        Store(MailApps.NewGoogleId);

        var found = await cache.FindAsync(ProviderCode.Gmail, MailApps.NewGoogleId, CancellationToken.None);

        Assert.True(found.IsSuccess);
    }

    [Fact]
    public async Task A_database_failure_is_temporary_and_keeps_the_last_good_read()
    {
        Store(MailApps.NewGoogleId);
        var cache = NewCache(configuredClientId: "");
        await cache.ReloadAsync(CancellationToken.None);
        _repository.Fails = true;

        Assert.False(await cache.ReloadAsync(CancellationToken.None));
        Assert.Equal(MailApps.NewGoogleId, cache.Current(ProviderCode.Gmail).Value.ClientId);

        var cold = NewCache(configuredClientId: "");
        var missing = await cold.FindAsync(ProviderCode.Gmail, MailApps.GoogleId, CancellationToken.None);
        Assert.Equal("MailProviderApp.Unavailable", missing.Error.Code);
    }

    [Fact]
    public async Task An_app_that_no_longer_exists_is_unknown()
    {
        var cache = NewCache(configuredClientId: "");

        var missing = await cache.FindAsync(ProviderCode.Gmail, MailApps.GoogleId, CancellationToken.None);

        Assert.Equal(MailProviderAppLookupErrors.UnknownCode, missing.Error.Code);
    }

    private MailProviderApp Store(string clientId)
    {
        var change = MailProviderApp
            .Prepare(null, ProviderCode.Gmail, MailApps.GoogleValues(clientId, "stored-secret"))
            .Value;
        var app = MailProviderApp.Register(change, null, _protector, null, DateTime.UtcNow);
        _repository.Apps.Add(app);
        return app;
    }

    private MailProviderAppsCache NewCache(string configuredClientId = MailApps.GoogleId) =>
        new(
            new ServiceCollection()
                .AddSingleton<IMailProviderAppRepository>(_repository)
                .BuildServiceProvider()
                .GetRequiredService<IServiceScopeFactory>(),
            _protector,
            Options.Create(new GoogleOAuthOptions { ClientId = configuredClientId, ClientSecret = "env-secret" }),
            Options.Create(new MicrosoftOAuthOptions()),
            Options.Create(new GmailWatchOptions()),
            Options.Create(new GmailPushWebhookOptions()),
            Options.Create(new GraphWatchOptions()),
            TimeProvider.System,
            NullLogger<MailProviderAppsCache>.Instance
        );
}

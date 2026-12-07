using BuildingBlocks.Persistence;
using BuildingBlocks.Security;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using TaxVision.Notification.Application.Email.Accounts;
using TaxVision.Notification.Domain.Emailing.Accounts;
using TaxVision.Notification.Infrastructure.Email.Accounts;
using TaxVision.Notification.Infrastructure.Email.Campaign;
using Fields = TaxVision.Notification.Domain.Emailing.Accounts.PlatformEmailAccountFields;

namespace TaxVision.Notification.Tests.EmailAccounts;

/// <summary>Lo guardado en la BD manda; sin fila rigen las variables de entorno y la primera carga no cambia nada.</summary>
public sealed class PlatformEmailSettingsTests
{
    private static CampaignEmailOptions Environment(string provider = "smtp2go") =>
        new()
        {
            Provider = provider,
            MaxPerMinute = 40,
            WebhookSecret = "environment-webhook-secret",
            Smtp = new()
            {
                Host = "mail.smtp2go.com",
                Port = 587,
                Username = "campaigns",
                Password = "env-password",
                FromAddress = "news@example.com",
                FromName = "News",
            },
            Api = new() { ApiKey = "api-env-key", FromAddress = "api@example.com" },
        };

    [Fact]
    public async Task Without_rows_the_environment_rules()
    {
        var host = new Host(Environment());

        Assert.Same(host.Configured, await host.Settings.CurrentAsync(default));
        Assert.Equal(["environment-webhook-secret"], await host.Settings.AcceptedAsync(default));
    }

    [Fact]
    public async Task Without_a_secret_anywhere_the_webhook_accepts_none() =>
        Assert.Empty(await new Host(new CampaignEmailOptions()).Settings.AcceptedAsync(default));

    [Theory]
    [InlineData("smtp2go")]
    [InlineData("smtp2go-api")]
    public async Task Seeding_copies_the_environment_once_and_sending_stays_the_same(string provider)
    {
        var host = new Host(Environment(provider));

        await host.Seeder.SeedAsync(default);
        await host.Seeder.SeedAsync(default);

        Assert.Equal(2, host.Accounts.Items.Count);
        Assert.All(host.Accounts.Items, account => Assert.Null(account.UpdatedByUserId));
        Assert.Equal(2, host.UnitOfWork.Saves);
        var options = await host.Settings.CurrentAsync(default);
        Assert.Equal(provider, options.Provider);
        Assert.Equal(40, options.MaxPerMinute);
        if (provider == "smtp2go")
        {
            Assert.Equal(
                ("mail.smtp2go.com", 587, true, "campaigns", "env-password", "news@example.com", "News"),
                (
                    options.Smtp.Host,
                    options.Smtp.Port,
                    options.Smtp.UseTls,
                    options.Smtp.Username,
                    options.Smtp.Password,
                    options.Smtp.FromAddress,
                    options.Smtp.FromName
                )
            );
        }
        else
        {
            Assert.Equal(("api-env-key", "api@example.com"), (options.Api.ApiKey, options.Api.FromAddress));
        }

        Assert.Equal(["environment-webhook-secret"], await host.Settings.AcceptedAsync(default));
    }

    [Fact]
    public void Nothing_is_seeded_without_credentials_or_with_an_unknown_provider()
    {
        Assert.Empty(PlatformEmailAccountSeeder.ConfiguredValues(new CampaignEmailOptions()));
        Assert.Equal(
            [PlatformEmailAccountDefinitions.Smtp2GoWebhook],
            PlatformEmailAccountSeeder.ConfiguredValues(Environment("typo")).Select(item => item.Code)
        );
    }

    [Fact]
    public async Task A_rotated_webhook_secret_keeps_the_previous_one_for_24_hours()
    {
        var host = new Host(Environment());
        await host.Seeder.SeedAsync(default);
        host.Change(PlatformEmailAccountDefinitions.Smtp2GoWebhook, Fields.WebhookSecret, "console-webhook-secret");

        Assert.Equal(
            ["console-webhook-secret", "environment-webhook-secret"],
            await host.Settings.AcceptedAsync(default)
        );
        host.Clock.Now += TimeSpan.FromHours(25);
        Assert.Equal(["console-webhook-secret"], await host.Settings.AcceptedAsync(default));
    }

    [Fact]
    public async Task Settings_are_read_again_after_30_seconds_or_when_invalidated()
    {
        var host = new Host(Environment());
        await host.Settings.CurrentAsync(default);
        await host.Settings.CurrentAsync(default);
        Assert.Equal(1, host.Accounts.Reads);

        host.Settings.Invalidate();
        await host.Settings.CurrentAsync(default);
        Assert.Equal(2, host.Accounts.Reads);

        host.Clock.Now += PlatformEmailSettings.Lifetime;
        await host.Settings.CurrentAsync(default);
        Assert.Equal(3, host.Accounts.Reads);
    }

    [Fact]
    public async Task If_the_database_fails_the_last_settings_stay_in_use()
    {
        var host = new Host(Environment());
        await host.Seeder.SeedAsync(default);
        host.Change(PlatformEmailAccountDefinitions.Campaigns, Fields.MaxPerMinute, "7");
        Assert.Equal(7, (await host.Settings.CurrentAsync(default)).MaxPerMinute);

        host.Accounts.Fails = true;
        host.Settings.Invalidate();

        Assert.Equal(7, (await host.Settings.CurrentAsync(default)).MaxPerMinute);
    }

    [Fact]
    public async Task With_another_encryption_key_the_environment_rules()
    {
        var host = new Host(Environment());
        await host.Seeder.SeedAsync(default);
        host.Protector.WrongKey = true;
        host.Settings.Invalidate();

        Assert.Same(host.Configured, await host.Settings.CurrentAsync(default));
    }

    private sealed class Host
    {
        public Host(CampaignEmailOptions configured)
        {
            Configured = configured;
            var provider = new ServiceCollection()
                .AddSingleton<IPlatformEmailAccountRepository>(Accounts)
                .AddSingleton<ISecretProtector>(Protector)
                .AddSingleton<IUnitOfWork>(UnitOfWork)
                .BuildServiceProvider();
            var scopes = provider.GetRequiredService<IServiceScopeFactory>();
            var monitor = new Monitor(configured);
            Settings = new(scopes, monitor, Clock, NullLogger<PlatformEmailSettings>.Instance);
            Seeder = new(
                scopes,
                monitor,
                Settings,
                Clock,
                new Lifetime(),
                NullLogger<PlatformEmailAccountSeeder>.Instance
            );
        }

        public CampaignEmailOptions Configured { get; }
        public FakeEmailAccounts Accounts { get; } = new();
        public FakeSecretProtector Protector { get; } = new();
        public FakeAccountsUnitOfWork UnitOfWork { get; } = new();
        public ManualClock Clock { get; } = new();
        public PlatformEmailSettings Settings { get; }
        public PlatformEmailAccountSeeder Seeder { get; }

        public void Change(string code, string field, string value)
        {
            var changed = PlatformEmailAccount.Configure(
                Accounts.Items.Single(account => account.Code == code),
                code,
                new Dictionary<string, string?> { [field] = value },
                Protector.Protect,
                Guid.NewGuid(),
                Clock.Now.UtcDateTime
            );
            Assert.True(changed.IsSuccess);
            Settings.Invalidate();
        }
    }

    private sealed class ManualClock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = new(2026, 12, 6, 12, 0, 0, TimeSpan.Zero);

        public override DateTimeOffset GetUtcNow() => Now;
    }

    private sealed class Monitor(CampaignEmailOptions value) : IOptionsMonitor<CampaignEmailOptions>
    {
        public CampaignEmailOptions CurrentValue => value;

        public CampaignEmailOptions Get(string? name) => value;

        public IDisposable? OnChange(Action<CampaignEmailOptions, string?> listener) => null;
    }

    private sealed class Lifetime : IHostApplicationLifetime
    {
        public CancellationToken ApplicationStarted => default;
        public CancellationToken ApplicationStopping => default;
        public CancellationToken ApplicationStopped => default;

        public void StopApplication() { }
    }
}

using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using BuildingBlocks.Infrastructure.Resilience;
using BuildingBlocks.Infrastructure.Security;
using BuildingBlocks.Persistence;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using TaxVision.Sms.Application;
using TaxVision.Sms.Application.Platform.Providers;
using TaxVision.Sms.Application.Providers;
using TaxVision.Sms.Domain.Providers;
using TaxVision.Sms.Infrastructure.Locking;
using TaxVision.Sms.Infrastructure.Providers;
using TaxVision.Sms.Infrastructure.Providers.Platform;
using TaxVision.Sms.Tests.Fakes;

namespace TaxVision.Sms.Tests.Providers;

/// <summary>
/// Lo guardado en la BD va encima de la configuración. Sin nada guardado, o sin llave, los envíos no cambian en nada.
/// </summary>
public sealed class SmsProviderSettingsTests
{
    private const string AccountSid = "AC" + "0123456789abcdef0123456789abcdef";

    private static readonly Dictionary<string, string?> Environment = new()
    {
        ["Sms:DefaultProvider"] = "infobip",
        ["Sms:ProviderOrder:0"] = "infobip",
        ["Sms:ProviderOrder:1"] = "twilio",
        ["Sms:ProviderOrder:2"] = "",
        ["Sms:Providers:infobip:BaseUrl"] = "https://vyg8je.api.infobip.com/",
        ["Sms:Providers:infobip:SenderId"] = "15550002222",
        ["Sms:Providers:infobip:Auth:Type"] = "apikey",
        ["Sms:Providers:infobip:Auth:Credential"] = "infobip-env-key",
        ["Sms:Providers:infobip:Webhook:Secret"] = "infobip-env-hook",
        ["Sms:Providers:twilio:BaseUrl"] = "https://api.twilio.com",
        ["Sms:Providers:twilio:SenderId"] = "+15550001111",
        ["Sms:Providers:twilio:Auth:Type"] = "basic",
        ["Sms:Providers:twilio:Auth:Credential"] = $"{AccountSid}:env-token",
    };

    [Fact]
    public void Without_saved_settings_the_options_are_identical_to_the_configuration()
    {
        // Toda la sección real, con los mapas del genérico: si se añade una propiedad y no se copia, falla.
        var configuration = new ConfigurationBuilder()
            .AddJsonFile(Path.Combine(ApiProjectDirectory(), "appsettings.json"))
            .AddInMemoryCollection(Environment)
            .Build();
        using var host = new Host(configuration);

        Assert.Equal(Json(host.Monitor<SmsProvidersOptions>()), Json(host.Overlay.Providers()));
        Assert.Equal(Json(host.Monitor<SmsOptions>()), Json(host.Overlay.Routing()));
        Assert.Equal(["infobip", "twilio"], host.Overlay.Order);
    }

    [Fact]
    public async Task Seeding_copies_the_environment_once_and_sending_stays_the_same()
    {
        using var host = new Host(Environment);
        var before = Json(host.Overlay.Providers());

        await host.SeedAndReloadAsync();
        await host.SeedAndReloadAsync();

        Assert.Equal(["twilio", "infobip"], host.Accounts.Items.Select(account => account.Code));
        Assert.All(host.Accounts.Items, account => Assert.Empty(account.DomainEvents));
        Assert.All(host.Accounts.Items, account => Assert.Null(account.UpdatedByUserId));
        Assert.Equal(["infobip", "twilio"], host.Accounts.Routing!.Order);
        Assert.Equal(1, host.UnitOfWork.SaveChangesCallCount);
        // La barra final de la URL es lo único que se normaliza.
        Assert.Equal(before.Replace("infobip.com/\"", "infobip.com\""), NullIfEmpty(Json(host.Overlay.Providers())));
    }

    [Fact]
    public async Task Saved_credentials_and_order_replace_the_environment_and_the_old_token_still_verifies()
    {
        using var host = new Host(Environment);
        await host.SeedAndReloadAsync();
        SmsProviderAccount.Configure(
            host.Accounts.Items.Single(account => account.Code == "twilio"),
            "twilio",
            new Dictionary<string, string?> { [SmsProviderFields.AuthToken] = "console-token" },
            host.Cipher.Protect,
            Guid.NewGuid(),
            DateTime.UtcNow
        );
        SmsRoutingPolicy.Set(host.Accounts.Routing, ["twilio"], _ => true, Guid.NewGuid(), DateTime.UtcNow);

        await host.Cache.ReloadAsync(CancellationToken.None);

        var auth = host.Overlay.Providers().Providers["twilio"].Auth;
        Assert.Equal($"{AccountSid}:console-token", auth.Credential);
        Assert.Equal($"{AccountSid}:env-token", auth.PreviousCredential);
        Assert.Equal(["twilio"], host.Overlay.Order);
        // La configuración original no se toca.
        Assert.Equal(
            $"{AccountSid}:env-token",
            host.Monitor<SmsProvidersOptions>().Providers["twilio"].Auth.Credential
        );
    }

    // CA-05 (D-88): el número de códigos de la consola llega al adapter.
    [Fact]
    public async Task Saved_code_number_reaches_the_provider_settings()
    {
        using var host = new Host(Environment);
        await host.SeedAndReloadAsync();
        SmsProviderAccount.Configure(
            host.Accounts.Items.Single(account => account.Code == "twilio"),
            "twilio",
            new Dictionary<string, string?> { [SmsProviderFields.CodesSenderId] = "+15550009999" },
            host.Cipher.Protect,
            Guid.NewGuid(),
            DateTime.UtcNow
        );

        await host.Cache.ReloadAsync(CancellationToken.None);

        Assert.Equal("+15550009999", host.Overlay.Providers().Providers["twilio"].CodesSenderId);
        Assert.Null(host.Overlay.Providers().Providers["infobip"].CodesSenderId);
    }

    [Fact]
    public async Task Without_the_encryption_key_nothing_is_stored_and_the_environment_keeps_working()
    {
        using var host = new Host(Environment);
        await host.SeedAndReloadAsync();
        var withoutKey = new SmsProviderSettingsCache(
            host.Scopes,
            new SmsProviderSecretCipher(Options.Create(new RotatingSecretProtectionOptions())),
            TimeProvider.System,
            NullLogger<SmsProviderSettingsCache>.Instance
        );

        await withoutKey.ReloadAsync(CancellationToken.None);

        Assert.Null(withoutKey.Get("twilio"));
        Assert.Empty(withoutKey.Order);
    }

    [Fact]
    public async Task With_another_encryption_key_the_whole_account_falls_back_to_the_environment()
    {
        using var host = new Host(Environment);
        await host.SeedAndReloadAsync();
        var otherKey = new SmsProviderSettingsCache(
            host.Scopes,
            Cipher(),
            TimeProvider.System,
            NullLogger<SmsProviderSettingsCache>.Instance
        );

        await otherKey.ReloadAsync(CancellationToken.None);

        Assert.Null(otherKey.Get("twilio"));
        Assert.Null(otherKey.Get("infobip"));
    }

    // Infobip con credencial y sin secreto rechazaría cada aviso: entonces no se manda la URL de webhook.
    [Theory]
    [InlineData("infobip-env-hook", "https://api.example.com")]
    [InlineData("", null)]
    public void The_public_webhook_url_is_derived_only_when_infobip_can_verify_it(string secret, string? expected)
    {
        var settings = new Dictionary<string, string?>(Environment)
        {
            ["Sms:Providers:infobip:Webhook:Secret"] = secret,
        };
        using var host = new Host(settings, "https://api.example.com");

        Assert.Equal(expected, host.Overlay.Providers().PublicWebhookBaseUrl);
    }

    [Theory]
    [InlineData("twilio", HttpStatusCode.OK, SmsProviderConnectionOutcome.Succeeded, null)]
    [InlineData("twilio", HttpStatusCode.Unauthorized, SmsProviderConnectionOutcome.Rejected, "authToken")]
    [InlineData("twilio", HttpStatusCode.NotFound, SmsProviderConnectionOutcome.Rejected, "accountSid")]
    [InlineData("infobip", HttpStatusCode.Forbidden, SmsProviderConnectionOutcome.Succeeded, null)]
    [InlineData("infobip", HttpStatusCode.Unauthorized, SmsProviderConnectionOutcome.Rejected, "apiKey")]
    [InlineData("infobip", HttpStatusCode.BadGateway, SmsProviderConnectionOutcome.Unreachable, null)]
    public async Task The_connection_test_only_reads(
        string code,
        HttpStatusCode status,
        SmsProviderConnectionOutcome expected,
        string? rejectedField
    )
    {
        using var host = new Host(Environment);
        var http = new Handler(status);

        var check = await Tester(host, http).TestAsync(code, null, CancellationToken.None);

        Assert.Equal((expected, rejectedField), (check.Outcome, check.RejectedField));
        Assert.Equal(
            code == "twilio"
                ? $"GET https://api.twilio.com/2010-04-01/Accounts/{AccountSid}.json"
                : "GET https://vyg8je.api.infobip.com/account/1/balance",
            Assert.Single(http.Calls)
        );
    }

    [Fact]
    public async Task The_generic_provider_is_never_called_by_the_test()
    {
        using var host = new Host(Environment);
        var http = new Handler(HttpStatusCode.OK);

        var check = await Tester(host, http).TestAsync("generic", null, CancellationToken.None);

        Assert.Equal(SmsProviderConnectionOutcome.NotTestable, check.Outcome);
        Assert.Empty(http.Calls);
    }

    private static SmsProviderConnectionTester Tester(Host host, Handler http) =>
        new(
            new Clients(http),
            Options.Create(host.Overlay.Providers()),
            NullLogger<SmsProviderConnectionTester>.Instance
        );

    private static SmsProviderSecretCipher Cipher() =>
        new(
            Options.Create(
                new RotatingSecretProtectionOptions
                {
                    MasterKey = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)),
                }
            )
        );

    private static string Json<T>(T value) => JsonSerializer.Serialize(value);

    // Un secreto sin guardar queda vacío en lugar de null: los adapters los tratan igual.
    private static string NullIfEmpty(string json) => json.Replace("\"Secret\":\"\"", "\"Secret\":null");

    private static string ApiProjectDirectory()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "TaxVision.slnx")))
            dir = dir.Parent;
        Assert.NotNull(dir);
        return Path.Combine(dir.FullName, "src", "Services", "Sms", "TaxVision.Sms.Api");
    }

    private sealed class Host : IDisposable
    {
        private readonly ServiceProvider _services;

        public Host(Dictionary<string, string?> settings, string? webhookBaseUrl = null)
            : this(new ConfigurationBuilder().AddInMemoryCollection(settings).Build(), webhookBaseUrl) { }

        public Host(IConfiguration configuration, string? webhookBaseUrl = null)
        {
            var services = new ServiceCollection();
            services.AddLogging();
            services.AddOptions<SmsOptions>().Bind(configuration.GetSection(SmsOptions.SectionName));
            services.AddOptions<SmsProvidersOptions>().Bind(configuration.GetSection(SmsProvidersOptions.SectionName));
            services.AddSmsProviders(configuration);
            services.AddHttpClient();
            services.AddSingleton(_ => new HttpResiliencePipelineRegistry());
            services.AddSingleton<ISmsProviderAccountRepository>(Accounts);
            services.AddSingleton<IUnitOfWork>(UnitOfWork);
            _services = services.BuildServiceProvider();
            Cache = new SmsProviderSettingsCache(
                Scopes,
                Cipher,
                TimeProvider.System,
                NullLogger<SmsProviderSettingsCache>.Instance
            );
            Overlay = new SmsProviderOptionsOverlay(
                Cache,
                _services.GetRequiredService<IOptionsMonitor<SmsProvidersOptions>>(),
                _services.GetRequiredService<IOptionsMonitor<SmsOptions>>(),
                new SmsWebhookBaseUrl(() => webhookBaseUrl)
            );
        }

        public FakeSmsProviderAccounts Accounts { get; } = new();
        public FakeUnitOfWork UnitOfWork { get; } = new();
        public SmsProviderSecretCipher Cipher { get; } = SmsProviderSettingsTests.Cipher();
        public SmsProviderSettingsCache Cache { get; }
        public SmsProviderOptionsOverlay Overlay { get; }
        public IServiceScopeFactory Scopes => _services.GetRequiredService<IServiceScopeFactory>();

        public T Monitor<T>() => _services.GetRequiredService<IOptionsMonitor<T>>().CurrentValue;

        public async Task SeedAndReloadAsync()
        {
            using var service = new SmsProviderSettingsService(
                Scopes,
                Cipher,
                Cache,
                new Lock(),
                TimeProvider.System,
                NullLogger<SmsProviderSettingsService>.Instance
            );
            await service.SeedAsync(CancellationToken.None);
            await Cache.ReloadAsync(CancellationToken.None);
        }

        public void Dispose() => _services.Dispose();
    }

    private sealed class Lock : IJobLeaderLock
    {
        public Task<IAsyncDisposable?> TryAcquireAsync(string key, TimeSpan ttl) =>
            Task.FromResult<IAsyncDisposable?>(new MemoryStream());
    }

    private sealed class Clients(HttpMessageHandler handler) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(handler, disposeHandler: false);
    }

    private sealed class Handler(HttpStatusCode status) : HttpMessageHandler
    {
        public List<string> Calls { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Calls.Add($"{request.Method} {request.RequestUri}");
            return Task.FromResult(new HttpResponseMessage(status));
        }
    }
}

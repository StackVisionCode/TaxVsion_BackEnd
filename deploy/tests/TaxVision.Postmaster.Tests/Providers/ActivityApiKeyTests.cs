using System.Net;
using System.Text.Json;
using BuildingBlocks.Messaging.PlatformIntegrationEvents;
using BuildingBlocks.Results;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using TaxVision.Postmaster.Application.Feedback;
using TaxVision.Postmaster.Application.Providers.Commands.UpsertSystemEmailProvider;
using TaxVision.Postmaster.Domain.Providers;
using TaxVision.Postmaster.Infrastructure.Feedback.Smtp2Go;
using TaxVision.Postmaster.Infrastructure.Seed;
using TaxVision.Postmaster.Tests.Consumers;
using TaxVision.Postmaster.Tests.Operations;

namespace TaxVision.Postmaster.Tests.Providers;

/// <summary>La llave con la que Postmaster consulta entregas en SMTP2GO se guarda desde la consola, probada y cifrada.</summary>
public sealed class ActivityApiKeyTests
{
    private const string Key = "api-0123456789ABCD";

    private readonly FakeSystemEmailProviderRepository _repository = new();
    private readonly FakeMessageBus _bus = new();

    private static UpsertSystemEmailProviderCommand Command(string? apiKey) =>
        new(
            "smtp-default",
            "SMTP2GO",
            EmailProviderType.Smtp,
            "no-reply@example.com",
            null,
            "mail.smtp2go.com",
            587,
            true,
            "relay",
            "smtp-password",
            60,
            Reason: "Saving the SMTP2GO lookup key",
            Operator: new PlatformOperatorStamp(Guid.NewGuid(), "203.0.113.7", "trace-ops"),
            ActivityApiKey: apiKey
        );

    private Task<Result> SaveAsync(
        UpsertSystemEmailProviderCommand command,
        ActivityApiKeyCheck answer = ActivityApiKeyCheck.Accepted
    ) =>
        UpsertSystemEmailProviderHandler.Handle(
            command,
            _repository,
            new FakeSecretProtector(),
            new FakeActivityApiKeyTester(answer),
            new FakeUnitOfWork(),
            _bus,
            CancellationToken.None
        );

    private async Task<SystemEmailProvider> StoredAsync() => (await _repository.GetByCodeAsync("smtp-default")).Value;

    [Fact]
    public async Task The_key_is_saved_and_the_audit_only_says_that_it_changed()
    {
        Assert.True((await SaveAsync(Command(Key))).IsSuccess);

        var stored = await StoredAsync();
        Assert.Equal(Key, stored.ActivityApiKeyCipher!.Cipher);
        Assert.Equal("ABCD", stored.ActivityApiKeyHint);
        var audit = string.Concat(_bus.Published.Select(m => JsonSerializer.Serialize(m, m.GetType())));
        Assert.Contains("activityLookupChanged", audit);
        Assert.DoesNotContain(Key, audit);
    }

    [Fact]
    public async Task A_blank_key_and_clearing_the_smtp_credentials_keep_it()
    {
        await SaveAsync(Command(Key));

        await SaveAsync(Command(" "));
        await SaveAsync(Command(null) with { Username = null, Password = null, ClearCredentials = true });

        var stored = await StoredAsync();
        Assert.Null(stored.PasswordCipher);
        Assert.Equal(Key, stored.ActivityApiKeyCipher!.Cipher);
    }

    [Theory]
    [InlineData(ActivityApiKeyCheck.Rejected, "SystemEmailProvider.ActivityApiKeyRejected")]
    [InlineData(ActivityApiKeyCheck.MissingPermission, "SystemEmailProvider.ActivityApiKeyPermission")]
    [InlineData(ActivityApiKeyCheck.Unreachable, "SystemEmailProvider.ActivityApiKeyUnreachable")]
    public async Task A_key_that_does_not_work_changes_nothing(ActivityApiKeyCheck answer, string error)
    {
        await SaveAsync(Command(Key));

        var result = await SaveAsync(Command("api-another-key-9999") with { Host = "mail-eu.smtp2go.com" }, answer);

        Assert.Equal(error, result.Error.Code);
        var stored = await StoredAsync();
        Assert.Equal(Key, stored.ActivityApiKeyCipher!.Cipher);
        Assert.Equal("mail.smtp2go.com", stored.Host);
    }

    [Theory]
    [InlineData("short")]
    [InlineData("api-with a space")]
    [InlineData("api-line\nbreak-1234")]
    public async Task A_malformed_key_is_rejected(string key) =>
        Assert.Equal(ActivityApiKey.Invalid, (await SaveAsync(Command(key))).Error);

    [Theory]
    [InlineData(200, "{}", ActivityApiKeyCheck.Accepted)]
    [InlineData(400, "E_ApiResponseCodes.API_EXCEPTION", ActivityApiKeyCheck.Rejected)]
    [InlineData(401, "", ActivityApiKeyCheck.Rejected)]
    [InlineData(400, "E_ApiResponseCodes.ENDPOINT_PERMISSION_DENIED", ActivityApiKeyCheck.MissingPermission)]
    [InlineData(403, "", ActivityApiKeyCheck.MissingPermission)]
    [InlineData(500, "", ActivityApiKeyCheck.Unreachable)]
    public async Task The_answer_of_SMTP2GO_is_classified(int status, string body, ActivityApiKeyCheck expected)
    {
        using var http = new HttpClient(new StubHandler((HttpStatusCode)status, body))
        {
            BaseAddress = new Uri("https://api.smtp2go.com/v3/"),
        };
        var tester = new Smtp2GoActivityApiKeyTester(http, NullLogger<Smtp2GoActivityApiKeyTester>.Instance);

        Assert.Equal(expected, await tester.TestAsync(Key, CancellationToken.None));
    }

    [Fact]
    public async Task The_saved_key_turns_the_lookup_on_without_a_restart_and_wins_over_the_configuration()
    {
        await using var db = OperationsTestData.NewDb();
        await SaveAsync(Command(null));
        var provider = await StoredAsync();
        db.SystemEmailProviders.Add(provider);
        await db.SaveChangesAsync();
        var stored = new Smtp2GoStoredApiKey(NullLogger<Smtp2GoStoredApiKey>.Instance);
        var handler = new StubHandler(HttpStatusCode.OK, "{}");
        using var http = new HttpClient(handler) { BaseAddress = new Uri("https://api.smtp2go.com/v3/") };
        var options = new Smtp2GoFeedbackOptions();
        var poller = new Smtp2GoActivityFeedbackPoller(
            http,
            Options.Create(options),
            NullLogger<Smtp2GoActivityFeedbackPoller>.Instance,
            stored
        );

        await stored.RefreshAsync(db, new FakeSecretProtector(), CancellationToken.None);
        Assert.False(poller.IsEnabled);

        provider.SetActivityApiKey(Key, "ABCD", DateTime.UtcNow);
        await db.SaveChangesAsync();
        options.ApiKey = "configured-key";
        await stored.RefreshAsync(db, new FakeSecretProtector(), CancellationToken.None);
        await poller.PollEngagementAsync(DateTime.UtcNow.AddHours(-1), DateTime.UtcNow, 10, CancellationToken.None);

        Assert.True(poller.IsEnabled);
        Assert.Equal(Key, handler.ApiKey);
    }

    [Fact]
    public async Task The_configured_key_is_copied_only_when_there_is_none()
    {
        await SaveAsync(Command(null));
        var provider = await StoredAsync();
        var protector = new FakeSecretProtector();

        Assert.False(SystemEmailProviderSeeder.CopyActivityApiKey(provider, " ", protector));
        Assert.True(SystemEmailProviderSeeder.CopyActivityApiKey(provider, Key, protector));
        Assert.False(SystemEmailProviderSeeder.CopyActivityApiKey(provider, "api-other-9999", protector));
        Assert.Equal(Key, provider.ActivityApiKeyCipher!.Cipher);
    }

    private sealed class StubHandler(HttpStatusCode status, string body) : HttpMessageHandler
    {
        public string? ApiKey { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            ApiKey = request.Headers.GetValues(Smtp2GoActivityFeedbackPoller.ApiKeyHeader).Single();
            return Task.FromResult(new HttpResponseMessage(status) { Content = new StringContent(body) });
        }
    }
}

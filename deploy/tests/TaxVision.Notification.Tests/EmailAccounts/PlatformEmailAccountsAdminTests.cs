using System.Net;
using System.Text.Json;
using BuildingBlocks.Messaging.PlatformIntegrationEvents;
using BuildingBlocks.Results;
using TaxVision.Notification.Application.Email.Accounts;
using TaxVision.Notification.Application.Platform;
using TaxVision.Notification.Domain.Emailing.Accounts;
using TaxVision.Notification.Infrastructure.Email.Accounts;
using Fields = TaxVision.Notification.Domain.Emailing.Accounts.PlatformEmailAccountFields;

namespace TaxVision.Notification.Tests.EmailAccounts;

/// <summary>La consola guarda la cuenta de campañas y el secreto del webhook sin exponerlos nunca.</summary>
public sealed class PlatformEmailAccountsAdminTests
{
    private const string Password = "campaign-password-1234";
    private const string Reason = "Quarterly credential rotation";
    private static readonly PlatformOperatorStamp Stamp = new(Guid.NewGuid(), "203.0.113.7", "trace-ops");

    private readonly FakeEmailAccounts _accounts = new();
    private readonly FakeSecretProtector _protector = new();
    private readonly Tester _tester = new();
    private readonly FakeAccountsUnitOfWork _unitOfWork = new();
    private readonly FakeAccountsPublisher _publisher = new();

    private static Dictionary<string, string?> Smtp() =>
        new()
        {
            [Fields.Transport] = "smtp",
            [Fields.Host] = "mail.smtp2go.com",
            [Fields.Port] = "2525",
            [Fields.UseTls] = "true",
            [Fields.Username] = "campaigns",
            [Fields.Password] = Password,
            [Fields.FromAddress] = "news@example.com",
        };

    private Task<Result<PlatformEmailAccountResponse>> ConfigureAsync(
        Dictionary<string, string?> values,
        string code = PlatformEmailAccountDefinitions.Campaigns,
        string? reason = Reason
    ) =>
        ConfigurePlatformEmailAccountHandler.Handle(
            new ConfigurePlatformEmailAccountCommand(code, values, reason, Stamp.OperatorUserId, Stamp),
            _accounts,
            _protector,
            _tester,
            _unitOfWork,
            _publisher,
            TimeProvider.System,
            CancellationToken.None
        );

    [Fact]
    public async Task Saving_stores_ciphertext_and_neither_audit_nor_response_carry_a_secret()
    {
        var result = await ConfigureAsync(Smtp());

        Assert.True(result.IsSuccess, result.IsFailure ? result.Error.Code : null);
        Assert.Equal(1, _unitOfWork.Saves);
        var audit = Assert.Single(_publisher.Published);
        var visible =
            JsonSerializer.Serialize(result.Value)
            + JsonSerializer.Serialize(audit, audit.GetType())
            + JsonSerializer.Serialize(_accounts.Items.Single().Fields);
        Assert.DoesNotContain(Password, visible);
        Assert.Contains(NotificationOperatorAudit.EmailAccountConfigured, visible);
        Assert.Contains("1234", visible);
    }

    [Theory]
    [InlineData(EmailAccountConnectionOutcome.Rejected, "EmailAccount.CredentialsRejected")]
    [InlineData(EmailAccountConnectionOutcome.Unreachable, "EmailAccount.Unreachable")]
    public async Task Credentials_that_fail_the_test_never_replace_the_ones_in_use(
        EmailAccountConnectionOutcome outcome,
        string error
    )
    {
        await ConfigureAsync(Smtp());
        var account = _accounts.Items.Single();
        var before = account.Field(Fields.Password)!.Value;
        _tester.Outcome = outcome;

        var result = await ConfigureAsync(new() { [Fields.Password] = "another-password" });

        Assert.Equal(error, result.Error.Code);
        // Con AutoApplyTransactions un cambio en memoria se guardaría.
        Assert.Equal(before, account.Field(Fields.Password)!.Value);
        Assert.Equal(1, account.Version);
        Assert.Equal(1, _unitOfWork.Saves);
    }

    [Fact]
    public async Task The_saved_password_is_never_sent_to_another_server()
    {
        await ConfigureAsync(Smtp());
        _tester.Last = null;

        var result = await ConfigureAsync(new() { [Fields.Host] = "mail.example.org" });

        Assert.Equal("EmailAccount.PasswordRequired", result.Error.Code);
        Assert.Null(_tester.Last);
        var retyped = await ConfigureAsync(
            new() { [Fields.Host] = "mail.example.org", [Fields.Password] = "new-password" }
        );
        Assert.True(retyped.IsSuccess);
        Assert.Equal("campaigns", _tester.Last![Fields.Username]);
    }

    [Fact]
    public async Task Switching_to_the_api_asks_for_its_key()
    {
        await ConfigureAsync(Smtp());

        Assert.Equal(
            PlatformEmailAccountErrors.FieldRequired(Fields.ApiKey),
            (await ConfigureAsync(new() { [Fields.Transport] = "api" })).Error
        );
        Assert.True(
            (await ConfigureAsync(new() { [Fields.Transport] = "api", [Fields.ApiKey] = "api-0123456789" })).IsSuccess
        );
    }

    [Fact]
    public async Task The_previous_webhook_secret_stays_valid_for_24_hours()
    {
        const string code = PlatformEmailAccountDefinitions.Smtp2GoWebhook;
        await ConfigureAsync(new() { [Fields.WebhookSecret] = "first-webhook-secret" }, code);
        await ConfigureAsync(new() { [Fields.WebhookSecret] = "second-webhook-secret" }, code);

        var field = _accounts.Items.Single().Field(Fields.WebhookSecret)!;
        Assert.True(field.PreviousIsValidAt(DateTime.UtcNow.AddHours(23)));
        Assert.False(field.PreviousIsValidAt(DateTime.UtcNow.AddHours(25)));
    }

    [Theory]
    [InlineData(Fields.Host, "localhost")]
    [InlineData(Fields.Host, "169.254.169.254")]
    [InlineData(Fields.Port, "70000")]
    [InlineData(Fields.UseTls, "yes")]
    [InlineData(Fields.FromAddress, "Name <news@example.com>")]
    [InlineData(Fields.FromName, "News\r\nBcc: other@example.com")]
    [InlineData(Fields.MaxPerMinute, "-1")]
    [InlineData(Fields.Transport, "ftp")]
    public async Task Invalid_values_save_nothing(string field, string value)
    {
        var values = Smtp();
        values[field] = value;

        Assert.Equal(PlatformEmailAccountErrors.FieldInvalid(field), (await ConfigureAsync(values)).Error);
        Assert.Empty(_accounts.Items);
        Assert.Empty(_publisher.Published);
    }

    [Fact]
    public async Task A_missing_reason_an_unknown_account_or_a_short_webhook_secret_save_nothing()
    {
        Assert.Equal("Platform.ReasonInvalid", (await ConfigureAsync(Smtp(), reason: "short")).Error.Code);
        Assert.Equal(PlatformEmailAccountErrors.NotSupported, (await ConfigureAsync([], "other")).Error);
        Assert.Equal(
            "EmailAccount.FieldInvalid",
            (
                await ConfigureAsync(
                    new() { [Fields.WebhookSecret] = "short" },
                    PlatformEmailAccountDefinitions.Smtp2GoWebhook
                )
            )
                .Error
                .Code
        );
        Assert.Equal(0, _unitOfWork.Saves);
    }

    // SMTP2GO contesta 400 a una llave que no existe.
    [Theory]
    [InlineData(200, "", EmailAccountConnectionOutcome.Succeeded)]
    [InlineData(403, "", EmailAccountConnectionOutcome.Succeeded)]
    [InlineData(400, "E_ApiResponseCodes.ENDPOINT_PERMISSION_DENIED", EmailAccountConnectionOutcome.Succeeded)]
    [InlineData(400, "E_ApiResponseCodes.API_EXCEPTION", EmailAccountConnectionOutcome.Rejected)]
    [InlineData(401, "", EmailAccountConnectionOutcome.Rejected)]
    [InlineData(302, "", EmailAccountConnectionOutcome.Unreachable)]
    [InlineData(503, "", EmailAccountConnectionOutcome.Unreachable)]
    public void The_api_answer_is_classified(int status, string body, EmailAccountConnectionOutcome expected) =>
        Assert.Equal(expected, PlatformEmailAccountTester.Classify((HttpStatusCode)status, body).Outcome);

    private sealed class Tester : IPlatformEmailAccountTester
    {
        public EmailAccountConnectionOutcome Outcome { get; set; } = EmailAccountConnectionOutcome.Succeeded;
        public IReadOnlyDictionary<string, string>? Last { get; set; }

        public Task<EmailAccountConnectionCheck> TestAsync(
            string code,
            IReadOnlyDictionary<string, string>? candidate,
            CancellationToken ct
        )
        {
            Last = candidate;
            return Task.FromResult(new EmailAccountConnectionCheck(Outcome));
        }
    }
}

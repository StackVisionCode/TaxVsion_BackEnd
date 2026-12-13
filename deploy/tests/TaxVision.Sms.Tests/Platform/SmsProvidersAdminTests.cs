using System.Text.Json;
using BuildingBlocks.Messaging.PlatformIntegrationEvents;
using BuildingBlocks.Results;
using TaxVision.Sms.Application.Platform;
using TaxVision.Sms.Application.Platform.Providers;
using TaxVision.Sms.Application.Providers;
using TaxVision.Sms.Domain.Providers;
using TaxVision.Sms.Tests.Fakes;

namespace TaxVision.Sms.Tests.Platform;

/// <summary>La consola guarda credenciales probadas antes con el proveedor y decide el orden de envío.</summary>
public sealed class SmsProvidersAdminTests
{
    private const string AccountSid = "AC" + "0123456789abcdef0123456789abcdef";
    private const string AuthToken = "twilio-token-1234";
    private const string Reason = "Quarterly credential rotation";
    private static readonly PlatformOperatorStamp Stamp = new(Guid.NewGuid(), "203.0.113.7", "trace-ops");

    private readonly FakeSmsProviderAccounts _accounts = new();
    private readonly FakeSmsProviderCipher _cipher = new();
    private readonly Tester _tester = new();
    private readonly FakeUnitOfWork _unitOfWork = new();
    private readonly FakeMessageBus _bus = new();

    private static Dictionary<string, string?> Twilio(string token = AuthToken) =>
        new()
        {
            [SmsProviderFields.AccountSid] = AccountSid,
            [SmsProviderFields.AuthToken] = token,
            [SmsProviderFields.SenderId] = "+15550001111",
        };

    private Task<Result<SmsProviderAdminResponse>> ConfigureAsync(
        Dictionary<string, string?> values,
        string code = "twilio",
        string? reason = Reason
    ) =>
        ConfigureSmsProviderHandler.Handle(
            new ConfigureSmsProviderCommand(code, values, reason, Stamp.OperatorUserId, Stamp),
            _accounts,
            _cipher,
            _tester,
            _unitOfWork,
            _bus,
            TimeProvider.System,
            CancellationToken.None
        );

    private Task<Result<SmsProvidersResponse>> RouteAsync(params string[] order) =>
        SetSmsRoutingHandler.Handle(
            new SetSmsRoutingCommand(order, Reason, Stamp.OperatorUserId, Stamp),
            _accounts,
            new MapSmsAdapterFactory(
                new Dictionary<string, ISmsProvider>
                {
                    ["twilio"] = new FakeSmsProvider(),
                    ["infobip"] = new FakeSmsProvider(),
                }
            ),
            _cipher,
            new Routing(),
            _unitOfWork,
            _bus,
            TimeProvider.System,
            CancellationToken.None
        );

    [Fact]
    public async Task Saving_stores_ciphertext_and_neither_audit_nor_response_carry_a_secret()
    {
        var result = await ConfigureAsync(Twilio());

        Assert.True(result.IsSuccess, result.IsFailure ? result.Error.Code : null);
        Assert.Equal(1, _unitOfWork.SaveChangesCallCount);
        var audit = Assert.Single(_bus.Published);
        var visible =
            JsonSerializer.Serialize(result.Value)
            + JsonSerializer.Serialize(audit, audit.GetType())
            + JsonSerializer.Serialize(_accounts.Items.Single().Fields);
        Assert.DoesNotContain(AuthToken, visible);
        Assert.Contains(SmsOperatorAudit.ProviderConfigured, visible);
        Assert.Contains("1234", visible);
    }

    [Theory]
    [InlineData(SmsProviderConnectionOutcome.Rejected, "SmsProvider.CredentialsRejected")]
    [InlineData(SmsProviderConnectionOutcome.Unreachable, "SmsProvider.Unreachable")]
    public async Task Credentials_the_provider_does_not_accept_never_replace_the_ones_in_use(
        SmsProviderConnectionOutcome outcome,
        string error
    )
    {
        await ConfigureAsync(Twilio());
        var account = _accounts.Items.Single();
        var before = account.Field(SmsProviderFields.AuthToken)!.Value;
        _tester.Outcome = outcome;

        var result = await ConfigureAsync(Twilio("another-token-9999"));

        Assert.Equal(error, result.Error.Code);
        // El agregado queda intacto: con AutoApplyTransactions un cambio en memoria se guardaría.
        Assert.Equal(before, account.Field(SmsProviderFields.AuthToken)!.Value);
        Assert.Equal(1, account.CredentialsVersion);
        Assert.Equal(1, _unitOfWork.SaveChangesCallCount);
    }

    [Fact]
    public async Task Rotating_the_token_keeps_the_previous_one_for_24_hours_and_tests_the_whole_account()
    {
        await ConfigureAsync(Twilio());

        await ConfigureAsync(new() { [SmsProviderFields.AuthToken] = "another-token-9999" });

        Assert.Equal(AccountSid, _tester.Last![SmsProviderFields.AccountSid]);
        Assert.Equal("another-token-9999", _tester.Last[SmsProviderFields.AuthToken]);
        var field = _accounts.Items.Single().Field(SmsProviderFields.AuthToken)!;
        Assert.True(field.PreviousIsValidAt(DateTime.UtcNow.AddHours(23)));
        Assert.False(field.PreviousIsValidAt(DateTime.UtcNow.AddHours(25)));
    }

    [Fact]
    public async Task A_missing_reason_key_or_supported_provider_saves_nothing()
    {
        Assert.Equal("Platform.ReasonInvalid", (await ConfigureAsync(Twilio(), reason: "short")).Error.Code);
        Assert.Equal(SmsProviderErrors.NotSupported, (await ConfigureAsync([], "fake")).Error);

        _cipher.IsAvailable = false;
        Assert.Equal("SmsProvider.EncryptionKeyMissing", (await ConfigureAsync(Twilio())).Error.Code);
        Assert.Empty(_accounts.Items);
        Assert.Equal(0, _unitOfWork.SaveChangesCallCount);
    }

    [Fact]
    public async Task The_saved_credential_is_never_sent_to_another_server()
    {
        var values = new Dictionary<string, string?>
        {
            [SmsProviderFields.BaseUrl] = "https://sms.example.com",
            [SmsProviderFields.Credential] = "generic-key-1234",
            [SmsProviderFields.SenderId] = "+15550001111",
        };
        Assert.True((await ConfigureAsync(values, "generic")).IsSuccess);

        var moved = new Dictionary<string, string?> { [SmsProviderFields.BaseUrl] = "https://sms.example.org" };
        Assert.Equal("SmsProvider.CredentialRequired", (await ConfigureAsync(moved, "generic")).Error.Code);

        moved[SmsProviderFields.Credential] = "generic-key-5678";
        Assert.True((await ConfigureAsync(moved, "generic")).IsSuccess);
    }

    // La URL recibe la credencial: nunca a un host interno ni a un dominio que no sea del proveedor.
    [Theory]
    [InlineData("infobip", "https://evil.example.com")]
    [InlineData("infobip", "https://api.infobip.com.evil.com")]
    [InlineData("generic", "http://sms.example.com")]
    [InlineData("generic", "https://169.254.169.254")]
    [InlineData("generic", "https://localhost")]
    [InlineData("textmaxx", "https://redis.internal")]
    public void Unsafe_base_urls_are_refused(string code, string url)
    {
        var result = SmsProviderAccount.Validate(
            null,
            code,
            new Dictionary<string, string?> { [SmsProviderFields.BaseUrl] = url }
        );

        Assert.Equal("SmsProvider.FieldInvalid", result.Error.Code);
        Assert.DoesNotContain(url, result.Error.Message);
    }

    [Fact]
    public async Task The_order_only_accepts_providers_with_saved_credentials()
    {
        await ConfigureAsync(Twilio());

        Assert.Equal("SmsProvider.NotConfigured", (await RouteAsync("twilio", "infobip")).Error.Code);
        Assert.Equal("SmsProvider.OrderInvalid", (await RouteAsync()).Error.Code);
        Assert.Equal("SmsProvider.OrderInvalid", (await RouteAsync("twilio", "twilio")).Error.Code);
        Assert.Null(_accounts.Routing);

        var result = await RouteAsync("twilio");

        Assert.Equal(["twilio"], result.Value.Order);
        Assert.Equal(["twilio"], _accounts.Routing!.Order);
        Assert.Equal(2, _bus.Published.Count);
    }

    [Fact]
    public async Task Saving_the_same_order_again_publishes_nothing()
    {
        await ConfigureAsync(Twilio());
        await RouteAsync("twilio");

        await RouteAsync("twilio");

        Assert.Equal(2, _bus.Published.Count);
        Assert.Equal(2, _unitOfWork.SaveChangesCallCount);
    }

    private sealed class Routing : ISmsRoutingInUse
    {
        public IReadOnlyList<string> Order => ["infobip"];
        public SmsCodeSending CodeSending => SmsCodeSending.SharedNumber;
    }

    private sealed class Tester : ISmsProviderConnectionTester
    {
        public SmsProviderConnectionOutcome Outcome { get; set; } = SmsProviderConnectionOutcome.Succeeded;
        public IReadOnlyDictionary<string, string>? Last { get; private set; }

        public Task<SmsProviderConnectionCheck> TestAsync(
            string code,
            IReadOnlyDictionary<string, string>? candidate,
            CancellationToken ct
        )
        {
            Last = candidate;
            return Task.FromResult(new SmsProviderConnectionCheck(Outcome));
        }
    }
}

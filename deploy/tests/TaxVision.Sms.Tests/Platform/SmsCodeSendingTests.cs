using BuildingBlocks.Messaging.PlatformIntegrationEvents;
using BuildingBlocks.Results;
using TaxVision.Sms.Application.Platform.Providers;
using TaxVision.Sms.Application.Providers;
using TaxVision.Sms.Domain.Providers;
using TaxVision.Sms.Tests.Fakes;

namespace TaxVision.Sms.Tests.Platform;

/// <summary>La consola decide si los códigos salen por el mismo número que las campañas o por uno aparte.</summary>
public sealed class SmsCodeSendingTests
{
    private const string Reason = "One number for now, as agreed";
    private static readonly DateTime Now = new(2026, 12, 13, 12, 0, 0, DateTimeKind.Utc);
    private static readonly Guid Actor = Guid.NewGuid();

    private readonly FakeSmsProviderAccounts _accounts = new();
    private readonly FakeUnitOfWork _unitOfWork = new();
    private readonly FakeMessageBus _bus = new();

    [Fact]
    public void The_first_load_keeps_what_the_platform_was_doing()
    {
        Assert.Equal(SmsCodeSending.SeparateNumber, Policy(codeNumber: true).CodeSending);
        Assert.Equal(SmsCodeSending.SharedNumber, Policy(codeNumber: false).CodeSending);
    }

    [Fact]
    public void A_separate_number_needs_a_provider_in_the_order_with_one()
    {
        var policy = Policy(codeNumber: false);

        var result = policy.ChangeCodeSending(SmsCodeSending.SeparateNumber, _ => false, Actor, Now);

        Assert.Equal("SmsProvider.CodeNumberRequired", result.Error.Code);
        Assert.Equal(SmsCodeSending.SharedNumber, policy.CodeSending);
    }

    [Fact]
    public void The_order_cannot_drop_the_only_provider_with_a_code_number_while_it_is_in_use()
    {
        var policy = Policy(codeNumber: true);

        var result = SmsRoutingPolicy.Set(policy, ["infobip"], _ => true, Actor, Now, code => code == "twilio");

        Assert.Equal("SmsProvider.CodeNumberRequired", result.Error.Code);
        Assert.Equal(["twilio"], policy.Order);
    }

    [Fact]
    public async Task Going_back_to_one_number_keeps_the_code_number_saved()
    {
        await SeedTwilioAsync(withCodeNumber: true);

        var result = await ChangeAsync(SmsCodeSending.SharedNumber);

        Assert.True(result.IsSuccess, result.IsFailure ? result.Error.Code : null);
        Assert.Equal("SharedNumber", result.Value.CodeSending);
        Assert.Equal(SmsCodeSending.SharedNumber, _accounts.Routing!.CodeSending);
        Assert.NotNull(_accounts.Items.Single().Field(SmsProviderFields.CodesSenderId));
        Assert.Single(_bus.Published);
        Assert.Equal(SmsCodeSending.SeparateNumber, await ChangedBackAsync());
    }

    [Fact]
    public async Task Saving_the_same_choice_again_records_nothing()
    {
        await SeedTwilioAsync(withCodeNumber: true);

        Assert.True((await ChangeAsync(SmsCodeSending.SeparateNumber)).IsSuccess);

        Assert.Empty(_bus.Published);
        Assert.Equal(0, _unitOfWork.SaveChangesCallCount);
    }

    [Fact]
    public async Task Without_a_code_number_or_a_reason_nothing_changes()
    {
        await SeedTwilioAsync(withCodeNumber: false);

        Assert.Equal("SmsProvider.CodeNumberRequired", (await ChangeAsync(SmsCodeSending.SeparateNumber)).Error.Code);
        Assert.Equal("Platform.ReasonInvalid", (await ChangeAsync(SmsCodeSending.SeparateNumber, "short")).Error.Code);
        Assert.Equal("SmsProvider.CodeSendingInvalid", (await ChangeAsync((SmsCodeSending)9)).Error.Code);
        Assert.Empty(_bus.Published);
    }

    private async Task<SmsCodeSending> ChangedBackAsync()
    {
        Assert.True((await ChangeAsync(SmsCodeSending.SeparateNumber)).IsSuccess);
        return _accounts.Routing!.CodeSending;
    }

    private static SmsRoutingPolicy Policy(bool codeNumber) =>
        SmsRoutingPolicy.Set(null, ["twilio"], _ => true, null, Now, _ => codeNumber).Value;

    private async Task SeedTwilioAsync(bool withCodeNumber)
    {
        var values = new Dictionary<string, string?>
        {
            [SmsProviderFields.AccountSid] = "AC0123456789abcdef0123456789abcdef",
            [SmsProviderFields.AuthToken] = "twilio-token-1234",
            [SmsProviderFields.SenderId] = "+15550001111",
            [SmsProviderFields.CodesSenderId] = withCodeNumber ? "+15550009999" : null,
        };
        var account = SmsProviderAccount.Configure(null, "twilio", values, v => v, null, Now).Value;
        await _accounts.AddAsync(account, CancellationToken.None);
        await _accounts.AddRoutingAsync(Policy(withCodeNumber), CancellationToken.None);
    }

    private Task<Result<SmsProvidersResponse>> ChangeAsync(SmsCodeSending mode, string reason = Reason) =>
        SetSmsCodeSendingHandler.Handle(
            new SetSmsCodeSendingCommand(
                mode,
                reason,
                Actor,
                new PlatformOperatorStamp(Actor, "203.0.113.7", "trace-ops")
            ),
            _accounts,
            new FakeSmsProviderCipher(),
            _unitOfWork,
            _bus,
            TimeProvider.System,
            CancellationToken.None
        );
}

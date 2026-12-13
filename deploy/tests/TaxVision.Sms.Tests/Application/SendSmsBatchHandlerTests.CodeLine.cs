using BuildingBlocks.Messaging.SmsIntegrationEvents;
using TaxVision.Sms.Application.Messages.Commands;
using TaxVision.Sms.Application.Providers;
using TaxVision.Sms.Domain.Messages;
using TaxVision.Sms.Domain.OptOut;
using TaxVision.Sms.Domain.Providers;
using TaxVision.Sms.Domain.ValueObjects;
using TaxVision.Sms.Tests.Fakes;

namespace TaxVision.Sms.Tests.Application;

// CA-05 (D-88): los códigos salen por un número aparte; un STOP al número compartido no los corta.
public sealed partial class SendSmsBatchHandlerTests
{
    private const string CodeNumber = "+15550009999";

    private static SmsSendItemDto Code(string idempotencyKey = "code-1") =>
        new(
            Customer,
            Phone,
            "Your code: 123456",
            null,
            idempotencyKey,
            "notification:sms:auth.otp_code",
            TemplateKey: "auth.otp_code",
            IsOneTimeCode: true
        );

    private static (FakeSmsProvider Provider, List<SmsSendRequest> Requests) CodeLineProvider(
        Harness h,
        Func<SmsSendRequest, SmsSendResult>? send = null
    )
    {
        var requests = new List<SmsSendRequest>();
        var provider = new FakeSmsProvider { Code = "codes" };
        provider.SendImpl = request =>
        {
            requests.Add(request);
            return send?.Invoke(request) ?? new SmsSendResult(true, "code-pm", null, null);
        };
        h.CodeLine.Add(new SmsCodeLineRoute(provider, CodeNumber));
        return (provider, requests);
    }

    private static SmsOptOut OptedOut(Guid tenantId)
    {
        var phone = PhoneE164.Create(Phone).Value;
        var row = SmsOptOut.CreateSubscribed(tenantId, SmsRecipientId.ForPhone(phone), phone, DateTime.UtcNow);
        row.OptOut("STOP", DateTime.UtcNow);
        return row;
    }

    [Fact]
    public async Task Code_goes_out_from_the_code_number_when_it_is_set_up()
    {
        var h = new Harness();
        var (codeProvider, requests) = CodeLineProvider(h);

        var result = await h.Run(Batch(Code()));

        Assert.Equal(nameof(SmsMessageStatus.Accepted), Assert.Single(result.Value.Results).Status);
        Assert.Equal(1, codeProvider.SendAsyncCallCount);
        Assert.Equal(0, h.Provider.SendAsyncCallCount);
        Assert.Equal(CodeNumber, Assert.Single(requests).SenderId);
    }

    [Fact]
    public async Task Stop_to_the_shared_number_does_not_block_a_code_from_the_code_number()
    {
        var h = new Harness();
        h.OptOuts.Seed(OptedOut(Tenant));
        var (codeProvider, _) = CodeLineProvider(h);

        var result = await h.Run(Batch(Code()));

        Assert.Equal(nameof(SmsMessageStatus.Accepted), Assert.Single(result.Value.Results).Status);
        Assert.Equal(1, codeProvider.SendAsyncCallCount);
    }

    [Fact]
    public async Task Without_a_code_number_the_code_uses_the_shared_number_and_its_stop()
    {
        var h = new Harness();
        SmsSendRequest? sent = null;
        h.Provider.SendImpl = request =>
        {
            sent = request;
            return new SmsSendResult(true, "pm", null, null);
        };

        await h.Run(Batch(Code()));
        Assert.Null(sent!.SenderId);

        var stopped = new Harness();
        stopped.OptOuts.Seed(OptedOut(Tenant));
        var result = await stopped.Run(Batch(Code()));
        Assert.Equal(nameof(SmsMessageStatus.Suppressed), Assert.Single(result.Value.Results).Status);
    }

    [Fact]
    public async Task Stop_to_the_code_number_blocks_the_next_code()
    {
        var h = new Harness();
        h.OptOuts.Seed(OptedOut(SmsCodeLine.ConsentOwnerTenantId));
        var (codeProvider, _) = CodeLineProvider(h);

        var result = await h.Run(Batch(Code()));

        Assert.Equal(nameof(SmsMessageStatus.Suppressed), Assert.Single(result.Value.Results).Status);
        Assert.Equal(0, codeProvider.SendAsyncCallCount);
        Assert.Single(h.Bus.Published.OfType<SmsMessageSuppressedIntegrationEvent>());
    }

    [Fact]
    public async Task Office_texts_never_use_the_code_number()
    {
        var h = new Harness();
        var (codeProvider, _) = CodeLineProvider(h);

        await h.Run(BatchFrom(Guid.NewGuid(), canViewAll: true, Item()));

        Assert.Equal(0, codeProvider.SendAsyncCallCount);
        Assert.Equal(1, h.Provider.SendAsyncCallCount);
    }

    [Fact]
    public async Task Carrier_block_on_the_code_number_is_kept_for_the_code_number_only()
    {
        var h = new Harness();
        CodeLineProvider(h, _ => new SmsSendResult(false, null, SmsSendFailure.RecipientOptedOut, "21610"));

        await h.Run(Batch(Code()));

        Assert.Contains(h.OptOuts.Added, o => o.TenantId == SmsCodeLine.ConsentOwnerTenantId && o.IsOptedOut);
        Assert.DoesNotContain(h.OptOuts.Added, o => o.TenantId == Tenant);
    }
}

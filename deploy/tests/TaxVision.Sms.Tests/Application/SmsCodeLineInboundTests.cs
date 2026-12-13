using Microsoft.Extensions.Logging.Abstractions;
using TaxVision.Sms.Application.Providers;
using TaxVision.Sms.Application.Webhooks.Commands;
using TaxVision.Sms.Domain.Messages;
using TaxVision.Sms.Domain.Providers;
using TaxVision.Sms.Domain.ValueObjects;
using TaxVision.Sms.Tests.Fakes;

namespace TaxVision.Sms.Tests.Application;

// CA-05 (D-88): un STOP al número de códigos solo apaga ese número; uno al compartido vale para todas las oficinas.
public sealed class SmsCodeLineInboundTests
{
    private const string Phone = "+18095551234";

    private static SmsMessage MessageTo(Guid tenantId) =>
        SmsMessage
            .Create(
                tenantId,
                Guid.NewGuid(),
                PhoneE164.Create(Phone).Value,
                SmsBody.Create("hi").Value,
                Guid.NewGuid().ToString("N"),
                "corr",
                Guid.NewGuid(),
                "fake",
                "docs",
                [],
                DateTime.UtcNow
            )
            .Value;

    private static async Task<FakeSmsOptOutRepository> Receive(string keyword, bool toCodeLine, params Guid[] tenants)
    {
        var messages = new FakeSmsMessageRepository();
        foreach (var tenant in tenants)
            messages.SeedPhoneHistory(MessageTo(tenant));
        var parsed = SmsInboundKeywords.Parse(keyword);
        var provider = new FakeSmsProvider
        {
            InboundMessage = new SmsInboundMessage(
                Phone,
                parsed,
                keyword,
                "inbound",
                Guid.NewGuid().ToString("N"),
                null,
                null,
                ToCodeLine: toCodeLine
            ),
        };
        var optOuts = new FakeSmsOptOutRepository();

        var result = await ProcessInboundHandler.Handle(
            new ProcessInboundCommand("fake", "{}", "sig"),
            new FakeSmsAdapterFactory(provider),
            new FakeSmsWebhookSecrets(),
            new FakeProcessedWebhookRepository(),
            messages,
            optOuts,
            new FakeUnitOfWork(),
            NullLogger<ProcessInboundCommand>.Instance,
            CancellationToken.None
        );
        Assert.True(result.IsSuccess);
        return optOuts;
    }

    [Fact]
    public async Task Stop_to_the_code_number_only_stops_the_code_number()
    {
        var office = Guid.NewGuid();

        var optOuts = await Receive("STOP", toCodeLine: true, office);

        var row = Assert.Single(optOuts.Added);
        Assert.Equal(SmsCodeLine.ConsentOwnerTenantId, row.TenantId);
        Assert.True(row.IsOptedOut);
    }

    [Fact]
    public async Task Stop_to_the_code_number_is_kept_even_if_no_office_texted_that_phone()
    {
        var optOuts = await Receive("STOP", toCodeLine: true);

        Assert.Contains(optOuts.Added, o => o.TenantId == SmsCodeLine.ConsentOwnerTenantId && o.IsOptedOut);
    }

    [Fact]
    public async Task Stop_to_the_shared_number_still_applies_to_every_office()
    {
        var officeA = Guid.NewGuid();
        var officeB = Guid.NewGuid();

        var optOuts = await Receive("STOP", toCodeLine: false, officeA, officeB);

        Assert.Contains(optOuts.Added, o => o.TenantId == officeA && o.IsOptedOut);
        Assert.Contains(optOuts.Added, o => o.TenantId == officeB && o.IsOptedOut);
        Assert.DoesNotContain(optOuts.Added, o => o.TenantId == SmsCodeLine.ConsentOwnerTenantId);
    }
}

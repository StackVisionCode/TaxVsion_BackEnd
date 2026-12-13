using TaxVision.Sms.Application.OptOut.Commands;
using TaxVision.Sms.Domain;
using TaxVision.Sms.Domain.OptOut;
using TaxVision.Sms.Domain.ValueObjects;
using TaxVision.Sms.Tests.Fakes;

namespace TaxVision.Sms.Tests.Application;

/// <summary>
/// PB-13 (D-75, CA-06): el portal muestra si el cliente mandó STOP, y el cliente solo vuelve a recibir SMS con la
/// prueba nueva (el texto que vio) y queda registrado que fue él.
/// </summary>
public sealed class PortalSmsConsentTests
{
    private const string Phone = "+12135550100";
    private const string OtherPhone = "+12135550199";
    private const string Disclosure = "Your tax office will send you news by text message. Reply STOP to opt out.";
    private static readonly Guid Tenant = Guid.NewGuid();
    private static readonly Guid Customer = Guid.NewGuid();
    private static readonly Guid Neighbor = Guid.NewGuid();
    private static readonly Guid PortalUser = Guid.NewGuid();
    private readonly FakeSmsOptOutRepository _optOuts = new();
    private readonly FakeUnitOfWork _unitOfWork = new();

    public PortalSmsConsentTests()
    {
        _optOuts.Seed(Stopped(Customer, Phone));
        _optOuts.Seed(Stopped(Neighbor, OtherPhone));
    }

    private static SmsOptOut Stopped(Guid customer, string phone)
    {
        var row = SmsOptOut.CreateSubscribed(Tenant, customer, PhoneE164.Create(phone).Value, DateTime.UtcNow);
        row.OptOut("STOP", DateTime.UtcNow);
        return row;
    }

    private Task<BuildingBlocks.Results.Result<PortalSmsStopResponse>> ResumeAsync(string? disclosure) =>
        ResumePortalSmsHandler.Handle(
            new ResumePortalSmsCommand(Tenant, Customer, PortalUser, disclosure),
            _optOuts,
            _unitOfWork,
            CancellationToken.None
        );

    [Fact]
    public async Task The_portal_sees_that_the_client_sent_stop()
    {
        var state = await GetPortalSmsStopHandler.Handle(
            new GetPortalSmsStopQuery(Tenant, Customer),
            _optOuts,
            CancellationToken.None
        );

        Assert.True(state.OptedOut);
    }

    [Fact]
    public async Task Resuming_from_the_portal_records_the_text_and_that_the_client_did_it()
    {
        var result = await ResumeAsync(Disclosure);

        Assert.True(result.IsSuccess);
        Assert.False(result.Value.OptedOut);
        var row = (await _optOuts.ListByTenantAndPhoneAsync(Tenant, Phone)).Single();
        Assert.Equal(
            (SmsOptOutStatus.Subscribed, (Guid?)PortalUser, Disclosure),
            (row.Status, row.OptedInByUserId, row.OptInDisclosure)
        );
        Assert.Contains("portal", row.OptInEvidence, StringComparison.OrdinalIgnoreCase);
        Assert.False(await _optOuts.IsPhoneOptedOutAsync(Tenant, Phone));
        Assert.True(await _optOuts.IsPhoneOptedOutAsync(Tenant, OtherPhone));
    }

    [Fact]
    public async Task Resuming_without_the_text_shown_keeps_the_stop()
    {
        var result = await ResumeAsync(null);

        Assert.Equal(SmsErrors.ConsentProofRequired.Code, result.Error.Code);
        Assert.True(await _optOuts.IsPhoneOptedOutAsync(Tenant, Phone));
        Assert.Equal(0, _unitOfWork.SaveChangesCallCount);
    }
}

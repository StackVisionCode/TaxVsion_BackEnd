using TaxVision.Sms.Application.OptOut.Commands;
using TaxVision.Sms.Domain;
using TaxVision.Sms.Domain.OptOut;
using TaxVision.Sms.Domain.ValueObjects;
using TaxVision.Sms.Tests.Fakes;

namespace TaxVision.Sms.Tests.Application;

/// <summary>
/// F1-04 (CA-06): quien mandó STOP solo vuelve a quedar suscrito con prueba nueva (el texto que aceptó) y queda
/// quién lo hizo. La baja manual sigue sin pedir nada.
/// </summary>
public sealed class SetSmsConsentHandlerTests
{
    private const string Phone = "+12135550100";
    private const string Disclosure = "I agree to receive marketing texts from Smith Tax. Reply STOP to opt out.";
    private static readonly Guid Tenant = Guid.NewGuid();
    private static readonly Guid Customer = Guid.NewGuid();
    private static readonly Guid Staff = Guid.NewGuid();
    private readonly FakeSmsOptOutRepository _optOuts = new();
    private readonly FakeUnitOfWork _unitOfWork = new();

    public SetSmsConsentHandlerTests()
    {
        var stopped = SmsOptOut.CreateSubscribed(Tenant, Customer, PhoneE164.Create(Phone).Value, DateTime.UtcNow);
        stopped.OptOut("STOP", DateTime.UtcNow);
        _optOuts.Seed(stopped);
    }

    private Task<BuildingBlocks.Results.Result<TaxVision.Sms.Application.OptOut.Queries.SmsOptOutSummaryResponse>> SetAsync(
        SetSmsConsentCommand command
    ) => SetSmsConsentHandler.Handle(command, _optOuts, _unitOfWork, CancellationToken.None);

    [Fact]
    public async Task A_number_that_sent_stop_is_not_subscribed_again_without_new_proof()
    {
        var result = await SetAsync(new(Tenant, Customer, Phone, SmsConsentAction.OptIn, Staff));

        Assert.Equal(SmsErrors.ConsentProofRequired.Code, result.Error.Code);
        Assert.True((await _optOuts.ListByTenantAndPhoneAsync(Tenant, Phone)).Single().IsOptedOut);
        Assert.Equal(0, _unitOfWork.SaveChangesCallCount);
    }

    [Fact]
    public async Task With_new_proof_it_is_subscribed_and_records_who_and_the_text()
    {
        var result = await SetAsync(
            new(Tenant, Customer, Phone, SmsConsentAction.OptIn, Staff, Disclosure, "Signed paper form #12")
        );

        Assert.True(result.IsSuccess);
        var row = (await _optOuts.ListByTenantAndPhoneAsync(Tenant, Phone)).Single();
        Assert.Equal(
            (SmsOptOutStatus.Subscribed, (Guid?)Staff, Disclosure, "Signed paper form #12"),
            (row.Status, row.OptedInByUserId, row.OptInDisclosure, row.OptInEvidence)
        );
    }

    [Fact]
    public async Task Opting_out_by_hand_needs_no_proof()
    {
        var result = await SetAsync(new(Tenant, Customer, Phone, SmsConsentAction.OptOut, Staff));

        Assert.True(result.IsSuccess);
    }
}

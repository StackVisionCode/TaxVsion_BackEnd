using BuildingBlocks.Results;
using TaxVision.Campaigns.Application.Consent;
using TaxVision.Campaigns.Application.Portal;
using TaxVision.Campaigns.Application.Runs.Audience;
using TaxVision.Campaigns.Domain.Campaigns;
using TaxVision.Campaigns.Domain.Consent;
using TaxVision.Campaigns.Domain.Runs;
using TaxVision.Campaigns.Domain.Unsubscribes;
using TaxVision.Campaigns.Tests.Fakes;

namespace TaxVision.Campaigns.Tests.Application;

/// <summary>
/// PB-13 (D-75): el cliente del portal se da de baja o vuelve a suscribirse a los correos y SMS de las campañas de su
/// oficina. La baja es real (la audiencia lo excluye) y no pide nada; volver a suscribirse guarda la prueba.
/// </summary>
public sealed class PortalMarketingSubscriptionsTests
{
    private const string Email = "ana@x.com";
    private const string Phone = "+15125550101";
    private const string EmailDisclosure =
        "Your tax office will send you news and announcements by email. You can turn this off anytime.";
    private const string SmsDisclosure =
        "Your tax office will send you news and announcements by text message. Reply STOP to opt out.";
    private static readonly Guid Tenant = Guid.NewGuid();
    private static readonly Guid Customer = Guid.NewGuid();
    private static readonly Guid PortalUser = Guid.NewGuid();
    private static readonly PortalCustomerContact Me = new("Ana@X.com", Phone);

    private readonly FakeContactRepository _contacts = new();
    private readonly FakeEmailUnsubscribeRepository _unsubscribes = new();
    private readonly FakeMarketingConsentRepository _consents;
    private readonly FakeUnitOfWork _unitOfWork = new();

    public PortalMarketingSubscriptionsTests() => _consents = new() { Contacts = _contacts };

    private Task<Result<PortalMarketingSubscriptionsResponse>> SetAsync(
        CampaignChannel channel,
        bool subscribed,
        string? disclosure = null,
        PortalCustomerContact? contact = null
    ) =>
        SetPortalMarketingSubscriptionHandler.Handle(
            new(Tenant, Customer, PortalUser, contact ?? Me, channel, subscribed, disclosure),
            _contacts,
            _unsubscribes,
            _consents,
            _unitOfWork,
            TimeProvider.System,
            CancellationToken.None
        );

    private Task<PortalMarketingSubscriptionsResponse> GetAsync(PortalCustomerContact? contact = null) =>
        GetPortalMarketingSubscriptionsHandler.Handle(
            new(Tenant, contact ?? Me),
            _contacts,
            _unsubscribes,
            _consents,
            CancellationToken.None
        );

    private async Task<string?> CampaignSkipReasonAsync(CampaignChannel channel)
    {
        var unit = new RunRecipientDraft(Customer.ToString("N"), channel, Email, Phone);
        var units = await UnsubscribedAudience.ExcludeAsync(Tenant, [unit], _unsubscribes, CancellationToken.None);
        units = await MarketingConsentAudience.ExcludeAsync(Tenant, units, _consents, null, CancellationToken.None);
        return Assert.Single(units).SkipReason;
    }

    [Fact]
    public async Task Turning_off_office_emails_unsubscribes_the_client_without_proof()
    {
        var result = await SetAsync(CampaignChannel.Email, subscribed: false);

        Assert.True(result.IsSuccess);
        var row = Assert.Single(_unsubscribes.Rows);
        Assert.Equal(
            (true, (EmailUnsubscribeSource?)EmailUnsubscribeSource.Portal, (Guid?)Customer, Email),
            (row.IsUnsubscribed, row.Source, row.CustomerId, row.Email)
        );
        Assert.Empty(_consents.Rows);
        Assert.False(result.Value.Email.Subscribed);
        Assert.Equal(UnsubscribedAudience.Reason, await CampaignSkipReasonAsync(CampaignChannel.Email));
    }

    [Fact]
    public async Task Turning_office_emails_back_on_records_web_form_proof_with_the_text_and_the_client()
    {
        await SetAsync(CampaignChannel.Email, subscribed: false);

        var result = await SetAsync(CampaignChannel.Email, subscribed: true, EmailDisclosure);

        Assert.True(result.IsSuccess);
        Assert.True(result.Value.Email.Subscribed);
        Assert.False(Assert.Single(_unsubscribes.Rows).IsUnsubscribed);
        var proof = Assert.Single(_consents.Rows);
        Assert.Equal(
            (CampaignChannel.Email, Email, ConsentSource.WebForm, EmailDisclosure, PortalUser),
            (proof.Channel, proof.Destination, proof.Source, proof.DisclosureText, proof.CapturedByUserId)
        );
        Assert.Contains(Customer.ToString("N"), proof.Evidence);
        Assert.Null(await CampaignSkipReasonAsync(CampaignChannel.Email));
    }

    [Fact]
    public async Task Subscribing_again_without_the_text_shown_changes_nothing()
    {
        await SetAsync(CampaignChannel.Email, subscribed: false);
        var saves = _unitOfWork.SaveChangesCallCount;

        var result = await SetAsync(CampaignChannel.Email, subscribed: true, disclosure: " ");

        Assert.Equal(MarketingConsentErrors.DisclosureRequired.Code, result.Error.Code);
        Assert.True(Assert.Single(_unsubscribes.Rows).IsUnsubscribed);
        Assert.Empty(_consents.Rows);
        Assert.Equal(saves, _unitOfWork.SaveChangesCallCount);
    }

    [Fact]
    public async Task Turning_off_office_texts_keeps_the_client_out_of_campaign_sms()
    {
        _consents.ProveSms(Tenant, Phone);

        var result = await SetAsync(CampaignChannel.Sms, subscribed: false);

        Assert.True(result.IsSuccess);
        Assert.False(result.Value.Sms.Subscribed);
        var contact = Assert.Single(_contacts.Store);
        Assert.Equal((true, (Guid?)Customer), (contact.IsOptedOut(CampaignChannel.Sms), contact.CustomerRef));
        Assert.Equal(MarketingConsentAudience.SmsOptedOutReason, await CampaignSkipReasonAsync(CampaignChannel.Sms));
    }

    [Fact]
    public async Task Turning_office_texts_back_on_records_proof_and_campaign_sms_go_out_again()
    {
        await SetAsync(CampaignChannel.Sms, subscribed: false);

        var result = await SetAsync(CampaignChannel.Sms, subscribed: true, SmsDisclosure);

        Assert.True(result.IsSuccess);
        Assert.True(result.Value.Sms.Subscribed);
        var contact = Assert.Single(_contacts.Store);
        Assert.False(contact.IsOptedOut(CampaignChannel.Sms));
        var proof = Assert.Single(_consents.Rows);
        Assert.Equal(
            (CampaignChannel.Sms, Phone, ConsentSource.WebForm, SmsDisclosure, PortalUser, (Guid?)contact.Id),
            (
                proof.Channel,
                proof.Destination,
                proof.Source,
                proof.DisclosureText,
                proof.CapturedByUserId,
                proof.ContactId
            )
        );
        Assert.Null(await CampaignSkipReasonAsync(CampaignChannel.Sms));
    }

    [Fact]
    public async Task Get_reports_each_channel_and_a_channel_without_destination_is_unavailable()
    {
        _consents.ProveSms(Tenant, Phone);

        var withPhone = await GetAsync();
        var withoutPhone = await GetAsync(new PortalCustomerContact(Email, null));

        Assert.Equal(new PortalChannelSubscription(true, true), withPhone.Email);
        Assert.Equal(new PortalChannelSubscription(true, true), withPhone.Sms);
        Assert.Equal(new PortalChannelSubscription(false, false), withoutPhone.Sms);
    }

    [Fact]
    public async Task Sms_without_consent_proof_reads_as_off()
    {
        var state = await GetAsync();

        Assert.Equal(new PortalChannelSubscription(true, false), state.Sms);
    }
}

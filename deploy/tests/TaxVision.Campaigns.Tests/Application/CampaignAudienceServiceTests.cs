using Microsoft.Extensions.Options;
using TaxVision.Campaigns.Application.Runs.Audience;
using TaxVision.Campaigns.Domain.Campaigns;
using TaxVision.Campaigns.Domain.Contacts;
using TaxVision.Campaigns.Domain.Runs;
using TaxVision.Campaigns.Tests.Fakes;

namespace TaxVision.Campaigns.Tests.Application;

/// <summary>
/// F1-04 (CA-04, CA-08): el marketing por SMS solo sale a quien tiene prueba de consentimiento, un contacto nuevo no
/// recibe nada sin suscribirse, y el correo de campaña no sale si la oficina no tiene dirección postal.
/// </summary>
public sealed class CampaignAudienceServiceTests
{
    private static readonly Guid Tenant = Guid.NewGuid();
    private static readonly Guid Actor = Guid.NewGuid();

    private readonly FakeContactRepository _contacts = new();
    private readonly FakeContactListRepository _lists = new();
    private readonly FakeCustomerAudienceClient _customers = new();
    private readonly FakeMarketingConsentRepository _consents = new();
    private readonly FakeOfficeFooterRefRepository _offices = new FakeOfficeFooterRefRepository().With(
        Tenant,
        "1 Main St, Austin, TX 78701"
    );

    [Fact]
    public async Task A_client_sms_without_consent_proof_is_skipped_and_with_proof_it_goes_out()
    {
        _customers.Seed(null, "+15125550101");
        _customers.Seed(null, "+15125550102");
        _consents.ProveSms(Tenant, "+15125550102");

        var units = await ResolveAsync(CampaignChannel.Sms, includeCustomers: true);

        Assert.Equal(
            [("+15125550101", "no_sms_consent"), ("+15125550102", null)],
            units.OrderBy(u => u.PhoneE164).Select(u => (u.PhoneE164, u.SkipReason)).ToArray()
        );
    }

    [Fact]
    public async Task A_new_contact_gets_no_marketing_until_it_subscribes_with_proof()
    {
        var list = ContactList.Create(Tenant, "Leads", null).Value;
        _lists.Seed(list);
        var fresh = Contact.Create(Tenant, "Ana", "ana@x.com", "+15125550103", ContactSource.Manual).Value;
        var subscribed = ConsentKit.Subscribed(
            Contact.Create(Tenant, "Beto", "beto@x.com", "+15125550104", ContactSource.Manual).Value,
            CampaignChannel.Email | CampaignChannel.Sms
        );
        foreach (var contact in new[] { fresh, subscribed })
        {
            _contacts.Seed(contact);
            list.AddMember(contact.Id);
        }
        _consents.ProveSms(Tenant, "+15125550104");

        var units = await ResolveAsync(CampaignChannel.Email | CampaignChannel.Sms, lists: [list.Id]);

        Assert.All(units.Where(u => u.Email == "ana@x.com"), u => Assert.Equal("not_subscribed", u.SkipReason));
        Assert.All(units.Where(u => u.Email == "beto@x.com"), u => Assert.Null(u.SkipReason));
    }

    [Fact]
    public async Task Campaign_email_is_not_sent_when_the_office_has_no_postal_address()
    {
        var offices = new FakeOfficeFooterRefRepository().With(Tenant, postalAddress: null);
        _customers.Seed("ana@x.com", null);

        var units = await ResolveAsync(CampaignChannel.Email, includeCustomers: true, offices: offices);

        Assert.Equal("no_postal_address", Assert.Single(units).SkipReason);
    }

    private async Task<IReadOnlyList<RunRecipientDraft>> ResolveAsync(
        CampaignChannel channels,
        bool includeCustomers = false,
        IReadOnlyCollection<Guid>? lists = null,
        FakeOfficeFooterRefRepository? offices = null
    )
    {
        var campaign = Campaign
            .Create(Tenant, Actor, "News", channels, "body", "subject", CampaignPurpose.OfficeUpdate)
            .Value;
        var service = new CampaignAudienceService(
            _contacts,
            _lists,
            _customers,
            new FakeCampaignCustomerAssignmentReader(),
            Options.Create(new CampaignsVisibilityOptions()),
            new FakeEmailUnsubscribeRepository(),
            _consents,
            offices ?? _offices
        );
        var resolved = await service.ResolveAsync(
            campaign,
            new CampaignAudienceRequest(Actor, lists ?? [], [], includeCustomers, null, true),
            CancellationToken.None
        );
        return resolved.Value;
    }
}

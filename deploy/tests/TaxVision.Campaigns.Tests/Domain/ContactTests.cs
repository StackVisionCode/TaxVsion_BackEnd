using TaxVision.Campaigns.Domain.Campaigns;
using TaxVision.Campaigns.Domain.Consent;
using TaxVision.Campaigns.Domain.Contacts;
using TaxVision.Campaigns.Tests.Fakes;

namespace TaxVision.Campaigns.Tests.Domain;

public sealed class ContactTests
{
    [Theory]
    [InlineData("no-at-sign")]
    [InlineData("ana@")]
    public void Create_InvalidEmail_IsRejected(string email)
    {
        var result = Contact.Create(Guid.NewGuid(), "Ana", email, null, ContactSource.Manual);

        Assert.True(result.IsFailure);
        Assert.Equal(ContactErrors.EmailInvalid, result.Error);
    }

    private static readonly Guid Tenant = Guid.NewGuid();

    [Fact]
    public void Create_requires_at_least_one_destination()
    {
        var result = Contact.Create(Tenant, "No Dest", null, null, ContactSource.Manual);
        Assert.True(result.IsFailure);
        Assert.Equal(ContactErrors.DestinationRequired, result.Error);
    }

    [Fact]
    public void Create_normalizes_email_to_lowercase_and_trims()
    {
        var contact = Contact.Create(Tenant, "  Ana  ", "  ANA@Example.COM ", null, ContactSource.Import).Value;
        Assert.Equal("ana@example.com", contact.Email);
        Assert.Equal("Ana", contact.Name);
        Assert.Null(contact.PhoneE164);
    }

    [Fact]
    public void Create_with_only_phone_is_allowed()
    {
        var contact = Contact.Create(Tenant, null, null, "+18295550000", ContactSource.Manual).Value;
        Assert.Equal("+18295550000", contact.PhoneE164);
        Assert.Null(contact.Email);
    }

    [Fact]
    public void OptOut_and_a_new_subscription_with_proof_toggle_per_channel()
    {
        var contact = Contact.Create(Tenant, null, "a@x.com", "+18295550000", ContactSource.Manual).Value;

        contact.OptOut(CampaignChannel.Email);
        Assert.True(contact.IsOptedOut(CampaignChannel.Email));
        Assert.False(contact.IsOptedOut(CampaignChannel.Sms));

        contact.Subscribe(CampaignChannel.Email, ConsentKit.Proof, ConsentKit.Staff, DateTime.UtcNow);
        Assert.False(contact.IsOptedOut(CampaignChannel.Email));
    }

    // F1-04 (CA-04, D-74): un contacto nuevo nace sin suscripción a marketing.
    [Fact]
    public void A_new_contact_is_not_subscribed_to_marketing_email_or_sms()
    {
        var contact = Contact.Create(Tenant, null, "a@x.com", "+18295550000", ContactSource.Manual).Value;

        Assert.False(contact.IsSubscribed(CampaignChannel.Email));
        Assert.False(contact.IsSubscribed(CampaignChannel.Sms));
    }

    // CA-04: la suscripción guarda quién, cuándo, cómo y el texto mostrado, una prueba por canal.
    [Fact]
    public void Subscribing_records_one_proof_per_channel_with_who_when_how_and_the_text_shown()
    {
        var contact = Contact.Create(Tenant, null, "a@x.com", "+18295550000", ContactSource.Manual).Value;
        var at = new DateTime(2026, 12, 10, 15, 0, 0, DateTimeKind.Utc);

        var proofs = contact
            .Subscribe(CampaignChannel.Email | CampaignChannel.Sms, ConsentKit.Proof, ConsentKit.Staff, at)
            .Value;

        Assert.Equal(
            [(CampaignChannel.Email, "a@x.com"), (CampaignChannel.Sms, "+18295550000")],
            proofs.Select(p => (p.Channel, p.Destination)).ToArray()
        );
        Assert.All(
            proofs,
            p =>
                Assert.Equal(
                    (ConsentSource.Manual, ConsentKit.Staff, at, ConsentKit.Proof.DisclosureText),
                    (p.Source, p.CapturedByUserId, p.CapturedAtUtc, p.DisclosureText)
                )
        );
        Assert.True(contact.IsSubscribed(CampaignChannel.Sms));
    }

    // CA-06: sin el texto que aceptó la persona no hay suscripción, tampoco tras una baja.
    [Fact]
    public void Subscribing_again_after_an_opt_out_needs_the_consent_text()
    {
        var contact = Contact.Create(Tenant, null, null, "+18295550000", ContactSource.Manual).Value;
        contact.OptOut(CampaignChannel.Sms);

        var result = contact.Subscribe(
            CampaignChannel.Sms,
            new ConsentProof(ConsentSource.Manual, "  "),
            ConsentKit.Staff,
            DateTime.UtcNow
        );

        Assert.Equal(MarketingConsentErrors.DisclosureRequired, result.Error);
        Assert.True(contact.IsOptedOut(CampaignChannel.Sms));
        Assert.False(contact.IsSubscribed(CampaignChannel.Sms));
    }

    [Fact]
    public void Changing_the_phone_drops_the_sms_subscription_until_new_proof()
    {
        var contact = ConsentKit.Subscribed(
            Contact.Create(Tenant, null, null, "+18295550000", ContactSource.Manual).Value,
            CampaignChannel.Sms
        );

        contact.Update(null, null, "+18295550001");

        Assert.False(contact.IsSubscribed(CampaignChannel.Sms));
    }

    [Fact]
    public void DestinationFor_returns_channel_appropriate_value()
    {
        var contact = Contact.Create(Tenant, null, "a@x.com", "+18295550000", ContactSource.Manual).Value;
        Assert.Equal("a@x.com", contact.DestinationFor(CampaignChannel.Email));
        Assert.Equal("+18295550000", contact.DestinationFor(CampaignChannel.Sms));
        Assert.Equal("+18295550000", contact.DestinationFor(CampaignChannel.WhatsApp));
        // Sin cliente detrás no hay a quién mandar Push ni In-App.
        Assert.Null(contact.DestinationFor(CampaignChannel.Push));
        Assert.Null(contact.DestinationFor(CampaignChannel.InApp));
    }

    [Fact]
    public void DestinationFor_push_and_in_app_is_the_customer_when_the_contact_is_a_client()
    {
        var customerId = Guid.NewGuid();
        var contact = Contact
            .Create(Tenant, null, "a@x.com", null, ContactSource.FromCustomer, customerRef: customerId)
            .Value;

        Assert.Equal(customerId.ToString("N"), contact.DestinationFor(CampaignChannel.Push));
        Assert.Equal(customerId.ToString("N"), contact.DestinationFor(CampaignChannel.InApp));
    }
}

public sealed class ContactListTests
{
    private static readonly Guid Tenant = Guid.NewGuid();

    [Fact]
    public void AddMember_is_idempotent()
    {
        var list = ContactList.Create(Tenant, "L", null).Value;
        var contactId = Guid.NewGuid();

        list.AddMember(contactId);
        list.AddMember(contactId);

        Assert.Single(list.Members);
    }

    [Fact]
    public void RemoveMember_removes_and_reports_missing()
    {
        var list = ContactList.Create(Tenant, "L", null).Value;
        var contactId = Guid.NewGuid();
        list.AddMember(contactId);

        Assert.True(list.RemoveMember(contactId).IsSuccess);
        Assert.Empty(list.Members);
        Assert.True(list.RemoveMember(contactId).IsFailure);
    }

    [Fact]
    public void Create_requires_name()
    {
        Assert.True(ContactList.Create(Tenant, "  ", null).IsFailure);
    }
}

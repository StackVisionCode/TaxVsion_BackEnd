using TaxVision.Campaigns.Domain.Campaigns;
using TaxVision.Campaigns.Domain.Consent;
using TaxVision.Campaigns.Domain.Contacts;
using TaxVision.Campaigns.Infrastructure.Persistence.Repositories;
using TaxVision.Campaigns.Tests.Fakes;

namespace TaxVision.Campaigns.Tests.Integration;

/// <summary>
/// F1-04 contra la base temporal: la prueba de consentimiento se guarda con el contacto y se busca por oficina, canal
/// y destino; la política guarda su historial. Solo filas de una oficina propia de la prueba.
/// </summary>
public sealed class MarketingConsentRepositoryIntegrationTests
{
    private readonly Guid _tenantId = Guid.NewGuid();

    [Fact]
    public async Task A_subscription_with_proof_is_found_only_for_its_office_and_channel()
    {
        var contact = Contact.Create(_tenantId, "Ana", "ana@x.com", "+12135550100", ContactSource.Manual).Value;
        var proofs = contact.Subscribe(CampaignChannel.Sms, ConsentKit.Proof, ConsentKit.Staff, DateTime.UtcNow).Value;
        await using (var db = CampaignsTestDatabase.NewContext(_tenantId))
        {
            await new ContactRepository(db).AddAsync(contact, CancellationToken.None);
            await new MarketingConsentRepository(db).AddRangeAsync(proofs, CancellationToken.None);
            await db.SaveChangesAsync();
        }

        await using var read = CampaignsTestDatabase.NewContext(_tenantId);
        var repo = new MarketingConsentRepository(read);
        var sms = await repo.ListProvenDestinationsAsync(
            _tenantId,
            CampaignChannel.Sms,
            ["+12135550100", "+12135550199"],
            CancellationToken.None
        );
        var email = await repo.ListProvenDestinationsAsync(
            _tenantId,
            CampaignChannel.Email,
            ["ana@x.com"],
            CancellationToken.None
        );
        var otherOffice = await repo.ListProvenDestinationsAsync(
            Guid.NewGuid(),
            CampaignChannel.Sms,
            ["+12135550100"],
            CancellationToken.None
        );

        Assert.Equal(["+12135550100"], sms);
        Assert.Empty(email);
        Assert.Empty(otherOffice);
        var stored = Assert.Single(await repo.ListForContactAsync(_tenantId, contact.Id, CancellationToken.None));
        Assert.Equal(
            (ConsentSource.Manual, ConsentKit.Staff, ConsentKit.Proof.DisclosureText),
            (stored.Source, stored.CapturedByUserId, stored.DisclosureText)
        );
    }

    [Fact]
    public async Task Only_phones_whose_contact_turned_off_campaign_sms_read_as_opted_out()
    {
        var stopped = Contact.Create(_tenantId, null, null, "+12135550110", ContactSource.FromCustomer).Value;
        stopped.OptOut(CampaignChannel.Sms);
        var emailOnly = Contact.Create(_tenantId, null, "bo@x.com", "+12135550111", ContactSource.Manual).Value;
        emailOnly.OptOut(CampaignChannel.Email);
        await using (var db = CampaignsTestDatabase.NewContext(_tenantId))
        {
            var contacts = new ContactRepository(db);
            await contacts.AddAsync(stopped, CancellationToken.None);
            await contacts.AddAsync(emailOnly, CancellationToken.None);
            await db.SaveChangesAsync();
        }

        await using var read = CampaignsTestDatabase.NewContext(_tenantId);
        var repo = new MarketingConsentRepository(read);
        var optedOut = await repo.ListSmsOptedOutDestinationsAsync(
            _tenantId,
            ["+12135550110", "+12135550111", "+12135550112"],
            CancellationToken.None
        );
        var otherOffice = await repo.ListSmsOptedOutDestinationsAsync(
            Guid.NewGuid(),
            ["+12135550110"],
            CancellationToken.None
        );

        Assert.Equal(["+12135550110"], optedOut);
        Assert.Empty(otherOffice);
    }

    [Fact]
    public async Task The_platform_policy_keeps_its_values_and_each_change_in_history()
    {
        var admin = Guid.NewGuid();
        await using (var db = CampaignsTestDatabase.NewContext(Guid.Empty))
        {
            var repo = new MarketingConsentPolicyRepository(db);
            var policy = await repo.GetAsync(CancellationToken.None);
            if (policy is null)
            {
                policy = MarketingConsentPolicy.CreateDefault(DateTime.UtcNow);
                await repo.AddAsync(policy, CancellationToken.None);
            }
            var opens = policy.SmsWindowOpens == new TimeOnly(9, 0) ? new TimeOnly(9, 30) : new TimeOnly(9, 0);
            Assert.True(
                policy.ChangeSmsWindow(opens, new TimeOnly(20, 0), "Quieter", admin, DateTime.UtcNow).IsSuccess
            );
            await db.SaveChangesAsync();
        }

        await using var read = CampaignsTestDatabase.NewContext(Guid.Empty);
        var reader = new MarketingConsentPolicyRepository(read);
        var rules = await reader.GetRulesAsync(CancellationToken.None);
        var last = (await reader.ListChangesAsync(1, CancellationToken.None))[0];

        Assert.Equal(new TimeOnly(20, 0), rules.SmsWindowCloses);
        Assert.True(rules.SmsProofRequired);
        Assert.Equal(("SmsWindow", admin), (last.Setting, last.ChangedBy));
    }
}

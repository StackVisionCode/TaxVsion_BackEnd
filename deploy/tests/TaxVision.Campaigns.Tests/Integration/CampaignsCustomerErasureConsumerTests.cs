using BuildingBlocks.CustomerVisibility;
using BuildingBlocks.Messaging.CustomerIntegrationEvents;
using BuildingBlocks.Tenancy;
using BuildingBlocks.Web.Common;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using TaxVision.Campaigns.Application.Purge;
using TaxVision.Campaigns.Domain.Campaigns;
using TaxVision.Campaigns.Domain.Consent;
using TaxVision.Campaigns.Domain.Contacts;
using TaxVision.Campaigns.Domain.Runs;
using TaxVision.Campaigns.Domain.Unsubscribes;
using TaxVision.Campaigns.Infrastructure.Purge;
using Xunit;

namespace TaxVision.Campaigns.Tests.Integration;

/// <summary>
/// PB-07 contra SQL real (base temporal): los contactos y destinatarios del cliente quedan sin datos personales; las
/// pruebas de consentimiento y las bajas se conservan con su destino; otros clientes y oficinas no cambian.
/// </summary>
public sealed class CampaignsCustomerErasureConsumerTests : IAsyncLifetime
{
    private readonly Guid _tenant = Guid.NewGuid();
    private readonly Guid _otherTenant = Guid.NewGuid();
    private readonly Guid _customer = Guid.NewGuid();
    private readonly Guid _otherCustomer = Guid.NewGuid();
    private readonly Guid _actor = Guid.NewGuid();
    private readonly string _email = $"ana.{Guid.NewGuid():N}@example.com";
    private const string Phone = "+15550301234";

    private Contact _optedOut = default!;
    private Contact _plain = default!;
    private Contact _other = default!;
    private Contact _otherOffice = default!;
    private ContactList _list = default!;

    public async Task InitializeAsync()
    {
        _optedOut = Contact.Create(_tenant, "Ana Lopez", _email, Phone, ContactSource.FromCustomer, _customer).Value;
        var consents = _optedOut
            .Subscribe(
                CampaignChannel.Email | CampaignChannel.Sms,
                new ConsentProof(ConsentSource.Manual, "I agree to receive offers."),
                _actor,
                DateTime.UtcNow
            )
            .Value;
        _optedOut.OptOut(CampaignChannel.Sms);
        _plain = Contact.Create(_tenant, "Ana L.", $"x{_email}", null, ContactSource.Manual, _customer).Value;
        _other = Contact
            .Create(_tenant, "Bob", "bob@example.com", null, ContactSource.FromCustomer, _otherCustomer)
            .Value;
        _otherOffice = Contact
            .Create(_otherTenant, "Ana Lopez", _email, Phone, ContactSource.FromCustomer, _customer)
            .Value;

        _list = ContactList.Create(_tenant, "VIP", null).Value;
        _list.AddMember(_optedOut.Id);
        _list.AddMember(_plain.Id);
        _list.AddMember(_other.Id);

        var campaign = Campaign
            .Create(_tenant, _actor, "Promo", CampaignChannel.Email, "body", "subj", CampaignPurpose.OfficeUpdate)
            .Value;
        var run = CampaignRun
            .Start(
                _tenant,
                campaign.Id,
                _actor,
                "manual",
                [
                    new RunRecipientDraft(
                        _customer.ToString("N"),
                        CampaignChannel.Email,
                        _email,
                        Phone,
                        "Ana Lopez",
                        Region: "TX"
                    ),
                    new RunRecipientDraft(
                        _otherCustomer.ToString("N"),
                        CampaignChannel.Email,
                        "bob@example.com",
                        null,
                        "Bob"
                    ),
                ]
            )
            .Value;

        var unsubscribe = EmailUnsubscribe.Issue(_tenant, _email, _customer, DateTime.UtcNow).Value;
        unsubscribe.Unsubscribe(DateTime.UtcNow, default);

        await using var db = CampaignsTestDatabase.NewContext(_tenant);
        db.Contacts.AddRange(_optedOut, _plain, _other, _otherOffice);
        db.MarketingConsents.AddRange(consents);
        db.ContactLists.Add(_list);
        db.Campaigns.Add(campaign);
        db.CampaignRuns.Add(run);
        db.EmailUnsubscribes.Add(unsubscribe);
        db.CustomerAssignmentProjections.Add(
            CustomerAssignmentProjection.Create(_tenant, _customer, _actor, DateTime.UtcNow)
        );
        db.CustomerAssignmentProjections.Add(
            CustomerAssignmentProjection.Create(_tenant, _otherCustomer, _actor, DateTime.UtcNow)
        );
        await db.SaveChangesAsync();
    }

    public async Task DisposeAsync()
    {
        foreach (var tenant in new[] { _tenant, _otherTenant })
        {
            await CampaignsTestDatabase.DeleteTenantAsync(tenant);
            await using var connection = new SqlConnection(CampaignsTestDatabase.ConnectionString);
            await connection.OpenAsync();
            await using var command = connection.CreateCommand();
            command.CommandText =
                "DELETE FROM MarketingConsents WHERE TenantId = @t; DELETE FROM EmailUnsubscribes WHERE TenantId = @t; "
                + "DELETE FROM CustomerAssignmentProjections WHERE TenantId = @t;";
            command.Parameters.AddWithValue("@t", tenant);
            await command.ExecuteNonQueryAsync();
        }
    }

    [Fact]
    public async Task Customer_contacts_and_recipients_lose_personal_data_but_opt_outs_stay()
    {
        var ack = await EraseAsync(_tenant);

        Assert.NotNull(ack);
        Assert.Equal("Campaigns", ack.Service);
        Assert.Equal(2, ack.AnonymizedRecords); // contacto dado de baja + destinatario
        Assert.Equal(4, ack.DeletedRecords); // contacto sin baja + 2 membresías + proyección
        Assert.Contains("OptOut", ack.Retained);
        Assert.Contains("MarketingConsent", ack.Retained);

        await using var db = CampaignsTestDatabase.NewContext(Guid.Empty);
        var contacts = await db.Contacts.IgnoreQueryFilters().Where(c => c.TenantId == _tenant).ToListAsync();
        Assert.DoesNotContain(contacts, c => c.Id == _plain.Id);
        var kept = Assert.Single(contacts, c => c.Id == _optedOut.Id);
        Assert.Null(kept.Name);
        Assert.Null(kept.CustomerRef);
        Assert.Null(kept.Email);
        Assert.Equal(Phone, kept.PhoneE164);
        Assert.True(kept.IsOptedOut(CampaignChannel.Sms));
        Assert.Equal(CampaignChannel.None, kept.SubscribedChannels);
        Assert.Equal("Bob", Assert.Single(contacts, c => c.Id == _other.Id).Name);
        Assert.Equal(
            "Ana Lopez",
            (await db.Contacts.IgnoreQueryFilters().SingleAsync(c => c.Id == _otherOffice.Id)).Name
        );

        var members = await db.Set<ContactListMember>()
            .IgnoreQueryFilters()
            .Where(m => m.TenantId == _tenant)
            .ToListAsync();
        Assert.Equal(_other.Id, Assert.Single(members).ContactId);

        var recipients = await db
            .CampaignRecipients.IgnoreQueryFilters()
            .Where(r => r.TenantId == _tenant)
            .ToListAsync();
        var erased = Assert.Single(recipients, r => r.ContactRef == _customer.ToString("N"));
        Assert.Null(erased.Email);
        Assert.Null(erased.PhoneE164);
        Assert.Null(erased.Name);
        Assert.Null(erased.Region);
        Assert.Equal("Bob", Assert.Single(recipients, r => r.ContactRef == _otherCustomer.ToString("N")).Name);

        var consents = await db.MarketingConsents.IgnoreQueryFilters().Where(c => c.TenantId == _tenant).ToListAsync();
        Assert.Equal(2, consents.Count);
        Assert.Contains(consents, c => c.Destination == _email);
        Assert.Contains(consents, c => c.Destination == Phone);
        var unsubscribe = await db.EmailUnsubscribes.IgnoreQueryFilters().SingleAsync(u => u.TenantId == _tenant);
        Assert.Equal(_email, unsubscribe.Email);
        Assert.True(unsubscribe.IsUnsubscribed);

        var projections = await db
            .CustomerAssignmentProjections.IgnoreQueryFilters()
            .Where(p => p.TenantId == _tenant && p.UserId != Guid.Empty)
            .ToListAsync();
        Assert.Equal(_otherCustomer, Assert.Single(projections).CustomerId);
    }

    [Fact]
    public async Task A_late_assignment_snapshot_does_not_bring_the_client_back()
    {
        await EraseAsync(_tenant);

        await using (var db = CampaignsTestDatabase.NewContext(Guid.Empty))
            await CustomerAssignmentsProjectionConsumer.Handle(
                new CustomerAssignmentsChangedIntegrationEvent
                {
                    TenantId = _tenant,
                    CustomerId = _customer,
                    AssigneeUserIds = [Guid.NewGuid()],
                    Version = DateTime.UtcNow.AddDays(1),
                },
                new CustomerAssignmentProjectionStore(db),
                db,
                new CorrelationContext(),
                CancellationToken.None
            );

        await using var check = CampaignsTestDatabase.NewContext(Guid.Empty);
        Assert.False(
            await check
                .CustomerAssignmentProjections.IgnoreQueryFilters()
                .AnyAsync(a => a.TenantId == _tenant && a.CustomerId == _customer && a.UserId != Guid.Empty)
        );
    }

    [Fact]
    public async Task Second_request_is_harmless()
    {
        await EraseAsync(_tenant);

        var retry = await EraseAsync(_tenant);

        Assert.NotNull(retry);
        Assert.Equal(0, retry.AnonymizedRecords);
        Assert.Equal(0, retry.DeletedRecords);
    }

    [Fact]
    public async Task Platform_tenant_is_ignored()
    {
        Assert.Null(await EraseAsync(PlatformTenant.Id));
    }

    private async Task<CustomerErasureStepCompletedIntegrationEvent?> EraseAsync(Guid tenant)
    {
        await using var db = CampaignsTestDatabase.NewContext(Guid.Empty);
        return await CampaignsCustomerErasureConsumer.Handle(
            new CustomerErasureRequestedIntegrationEvent
            {
                TenantId = tenant,
                CustomerId = _customer,
                ErasureId = Guid.NewGuid(),
                RequestedByUserId = _actor,
                RequestedAtUtc = DateTime.UtcNow,
            },
            new CampaignsCustomerErasureParticipant(db),
            db,
            TimeProvider.System,
            NullLogger<CustomerErasureRequestedIntegrationEvent>.Instance,
            CancellationToken.None
        );
    }
}

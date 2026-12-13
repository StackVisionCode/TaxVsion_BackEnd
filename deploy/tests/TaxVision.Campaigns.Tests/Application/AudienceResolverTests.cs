using TaxVision.Campaigns.Application.Runs.Audience;
using TaxVision.Campaigns.Domain.Campaigns;
using TaxVision.Campaigns.Domain.Contacts;
using TaxVision.Campaigns.Domain.Runs;
using TaxVision.Campaigns.Tests.Fakes;

namespace TaxVision.Campaigns.Tests.Application;

public sealed class AudienceResolverTests
{
    private static readonly Guid Tenant = Guid.NewGuid();
    private const CampaignChannel EmailSms = CampaignChannel.Email | CampaignChannel.Sms;

    private sealed class Harness
    {
        public FakeContactRepository Contacts { get; } = new();
        public FakeContactListRepository Lists { get; } = new();
        public ContactList List { get; }

        public Harness()
        {
            List = ContactList.Create(Tenant, "L", null).Value;
            Lists.Seed(List);
        }

        public Contact AddContact(string? email, string? phone)
        {
            var c = Contact.Create(Tenant, null, email, phone, ContactSource.Manual).Value;
            // CA-04: suscrito con prueba a los canales que tiene.
            var channels =
                (email is null ? CampaignChannel.None : CampaignChannel.Email)
                | (phone is null ? CampaignChannel.None : CampaignChannel.Sms);
            ConsentKit.Subscribed(c, channels);
            Contacts.Seed(c);
            List.AddMember(c.Id);
            return c;
        }
    }

    [Fact]
    public async Task Resolves_one_unit_per_contact_and_channel_with_destination()
    {
        var h = new Harness();
        h.AddContact("ana@x.com", null); // Email only
        h.AddContact("beto@x.com", "+18290000001"); // Email + Sms

        var units = (await AudienceResolver.ResolveAsync(Tenant, EmailSms, [h.List.Id], [], h.Contacts, h.Lists)).Value;

        // Ana sin teléfono queda registrada como SMS Skipped(no_destination).
        var sendable = units.Where(u => u.SkipReason is null).ToList();
        Assert.Equal(3, sendable.Count);
        Assert.Equal(2, sendable.Count(u => u.Channel == CampaignChannel.Email));
        Assert.Equal(1, sendable.Count(u => u.Channel == CampaignChannel.Sms));
        var skipped = Assert.Single(units, u => u.SkipReason is not null);
        Assert.Equal(("no_destination", CampaignChannel.Sms), (skipped.SkipReason, skipped.Channel));
    }

    [Fact]
    public async Task Excludes_channel_the_contact_opted_out_of()
    {
        var h = new Harness();
        h.AddContact("ana@x.com", null);
        var beto = h.AddContact("beto@x.com", "+18290000001");
        beto.OptOut(CampaignChannel.Email);

        var units = (await AudienceResolver.ResolveAsync(Tenant, EmailSms, [h.List.Id], [], h.Contacts, h.Lists)).Value;

        // Ana Email + Beto Sms; Beto Email queda Skipped(opted_out), Ana Sms Skipped(no_destination).
        Assert.Equal(2, units.Count(u => u.SkipReason is null));
        var optedOut = Assert.Single(units, u => u.Channel == CampaignChannel.Email && u.Email == "beto@x.com");
        Assert.Equal("opted_out", optedOut.SkipReason);
    }

    [Fact]
    public async Task Dedupes_by_channel_and_destination()
    {
        var h = new Harness();
        h.AddContact("dup@x.com", null);
        h.AddContact("dup@x.com", null); // mismo destino → una sola unidad Email

        var units = (
            await AudienceResolver.ResolveAsync(Tenant, CampaignChannel.Email, [h.List.Id], [], h.Contacts, h.Lists)
        ).Value;

        Assert.Single(units);
    }

    [Fact]
    public async Task Includes_manual_entries()
    {
        var h = new Harness();
        h.AddContact("ana@x.com", null);

        var units = (
            await AudienceResolver.ResolveAsync(
                Tenant,
                CampaignChannel.Email,
                [h.List.Id],
                [new ManualAudienceEntry("manual@x.com", null)],
                h.Contacts,
                h.Lists
            )
        ).Value;

        Assert.Equal(2, units.Count);
        Assert.Contains(units, u => u.Email == "manual@x.com");
    }

    [Fact]
    public async Task Empty_audience_resolves_to_no_units()
    {
        var h = new Harness();
        var units = (await AudienceResolver.ResolveAsync(Tenant, EmailSms, [], [], h.Contacts, h.Lists)).Value;
        Assert.Empty(units);
    }

    [Fact]
    public async Task Includes_customers_when_requested_and_dedupes_against_lists()
    {
        var h = new Harness();
        h.AddContact("ana@x.com", null); // en lista
        var customers = new FakeCustomerAudienceClient();
        customers.Seed("ana@x.com", null); // mismo destino que Ana → dedupe
        customers.Seed("cliente@x.com", "+18290000009"); // cliente nuevo (email + phone)

        var units = (
            await AudienceResolver.ResolveAsync(
                Tenant,
                EmailSms,
                [h.List.Id],
                [],
                h.Contacts,
                h.Lists,
                includeCustomers: true,
                customerClient: customers
            )
        ).Value;

        // Ana Email (lista) + cliente Email + cliente Sms = 3 enviables (ana@ del cliente deduplicada)
        var sendable = units.Where(u => u.SkipReason is null).ToList();
        Assert.Equal(3, sendable.Count);
        Assert.Equal(2, sendable.Count(u => u.Channel == CampaignChannel.Email));
        Assert.Equal(1, sendable.Count(u => u.Channel == CampaignChannel.Sms));
    }

    [Fact]
    public async Task Does_not_call_customers_when_flag_off()
    {
        var h = new Harness();
        h.AddContact("ana@x.com", null);
        var units = (
            await AudienceResolver.ResolveAsync(
                Tenant,
                EmailSms,
                [h.List.Id],
                [],
                h.Contacts,
                h.Lists,
                includeCustomers: false,
                customerClient: new FakeCustomerAudienceClient()
            )
        ).Value;
        Assert.Single(units, u => u.SkipReason is null); // solo Ana Email
    }

    [Fact]
    public async Task Restricts_customers_to_the_assigned_set_P2()
    {
        var h = new Harness();
        var customers = new FakeCustomerAudienceClient();
        customers.Seed("assigned@x.com", null); // asignado al actor
        customers.Seed("other@x.com", null); // NO asignado
        var assignedCustomerId = customers.Members[0].CustomerId;

        var units = (
            await AudienceResolver.ResolveAsync(
                Tenant,
                CampaignChannel.Email,
                [],
                [],
                h.Contacts,
                h.Lists,
                includeCustomers: true,
                customerClient: customers,
                restrictCustomerIds: new HashSet<Guid> { assignedCustomerId }
            )
        ).Value;

        // Solo el cliente asignado entra en la audiencia; el otro se excluye.
        Assert.Single(units);
        Assert.Equal("assigned@x.com", units[0].Email);
    }

    [Fact]
    public async Task Empty_restrict_set_yields_no_customers_P2()
    {
        var h = new Harness();
        var customers = new FakeCustomerAudienceClient();
        customers.Seed("a@x.com", null);
        customers.Seed("b@x.com", null);

        var units = (
            await AudienceResolver.ResolveAsync(
                Tenant,
                CampaignChannel.Email,
                [],
                [],
                h.Contacts,
                h.Lists,
                includeCustomers: true,
                customerClient: customers,
                restrictCustomerIds: new HashSet<Guid>()
            )
        ).Value;

        // Actor sin clientes asignados → ningún cliente en la audiencia.
        Assert.Empty(units);
    }

    [Fact]
    public async Task Null_restrict_set_includes_all_customers_P2()
    {
        var h = new Harness();
        var customers = new FakeCustomerAudienceClient();
        customers.Seed("a@x.com", null);
        customers.Seed("b@x.com", null);

        var units = (
            await AudienceResolver.ResolveAsync(
                Tenant,
                CampaignChannel.Email,
                [],
                [],
                h.Contacts,
                h.Lists,
                includeCustomers: true,
                customerClient: customers,
                restrictCustomerIds: null
            )
        ).Value;

        // Sin restricción (flag off / view_all / agendado) → todos los clientes activos.
        Assert.Equal(2, units.Count);
    }

    [Fact]
    public async Task Resolve_CustomerDirectoryIncomplete_ReturnsAudienceIncomplete()
    {
        var h = new Harness();
        var customers = new FakeCustomerAudienceClient { IsComplete = false };
        customers.Seed("a@x.com", null);
        customers.Seed("b@x.com", null);

        var result = await AudienceResolver.ResolveAsync(
            Tenant,
            CampaignChannel.Email,
            [],
            [],
            h.Contacts,
            h.Lists,
            includeCustomers: true,
            customerClient: customers
        );

        Assert.True(result.IsFailure);
        Assert.Equal(CampaignRunErrors.AudienceIncomplete, result.Error);
    }

    private static Contact AddClientContact(Harness h, string email, Guid customerId)
    {
        var c = Contact.Create(Tenant, null, email, null, ContactSource.FromCustomer, customerId).Value;
        h.Contacts.Seed(c);
        h.List.AddMember(c.Id);
        return c;
    }

    [Fact]
    public async Task Push_from_clients_creates_one_unit_per_customer()
    {
        var h = new Harness();
        var customers = new FakeCustomerAudienceClient();
        customers.Seed("a@x.com", null);
        customers.Seed(null, "+18290000001");

        var units = (
            await AudienceResolver.ResolveAsync(
                Tenant,
                CampaignChannel.Push,
                [],
                [],
                h.Contacts,
                h.Lists,
                includeCustomers: true,
                customerClient: customers
            )
        ).Value;

        Assert.Equal(2, units.Count);
        Assert.All(units, u => Assert.Null(u.SkipReason));
        Assert.Equal(
            customers.Members.Select(m => m.CustomerId.ToString("N")).Order(),
            units.Select(u => u.ContactRef).Order()
        );
    }

    [Fact]
    public async Task Push_dedupes_a_client_that_is_also_in_a_list()
    {
        var h = new Harness();
        var customers = new FakeCustomerAudienceClient();
        customers.Seed("a@x.com", null);
        var customerId = customers.Members[0].CustomerId;
        AddClientContact(h, "a@x.com", customerId);

        var units = (
            await AudienceResolver.ResolveAsync(
                Tenant,
                CampaignChannel.Push,
                [h.List.Id],
                [],
                h.Contacts,
                h.Lists,
                includeCustomers: true,
                customerClient: customers
            )
        ).Value;

        var unit = Assert.Single(units);
        Assert.Equal(customerId.ToString("N"), unit.ContactRef);
    }

    [Fact]
    public async Task Push_for_an_external_contact_or_manual_entry_is_skipped_without_customer_account()
    {
        var h = new Harness();
        h.AddContact("ext@x.com", null);

        var units = (
            await AudienceResolver.ResolveAsync(
                Tenant,
                CampaignChannel.Push,
                [h.List.Id],
                [new ManualAudienceEntry("manual@x.com", null)],
                h.Contacts,
                h.Lists
            )
        ).Value;

        Assert.Equal(2, units.Count);
        Assert.All(units, u => Assert.Equal("no_customer_account", u.SkipReason));
    }

    [Fact]
    public async Task Push_respects_the_contact_opt_out_as_a_skipped_unit()
    {
        var h = new Harness();
        var contact = AddClientContact(h, "a@x.com", Guid.NewGuid());
        contact.OptOut(CampaignChannel.Push);

        var units = (
            await AudienceResolver.ResolveAsync(Tenant, CampaignChannel.Push, [h.List.Id], [], h.Contacts, h.Lists)
        ).Value;

        Assert.Equal("opted_out", Assert.Single(units).SkipReason);
    }

    // CA-02: la preferencia del cliente se busca con su id; la unidad del contacto de lista lleva el id del cliente.
    [Fact]
    public async Task A_list_contact_of_a_client_is_sent_under_the_client_id()
    {
        var h = new Harness();
        var customerId = Guid.NewGuid();
        var contact = AddClientContact(h, "client@x.com", customerId);
        AddClientContact(h, "other@x.com", Guid.NewGuid());
        h.AddContact("lead@x.com", null);

        var units = (
            await AudienceResolver.ResolveAsync(Tenant, CampaignChannel.Email, [h.List.Id], [], h.Contacts, h.Lists)
        ).Value;

        var unit = Assert.Single(units, u => u.Email == "client@x.com");
        Assert.Equal(customerId.ToString("N"), unit.ContactRef);
        Assert.NotEqual(contact.Id.ToString("N"), unit.ContactRef);
        Assert.Equal(3, units.Count(u => u.SkipReason is null));
    }

    [Fact]
    public async Task A_list_contact_of_an_archived_client_is_skipped_in_every_channel()
    {
        var h = new Harness();
        var archivedId = Guid.NewGuid();
        AddClientContact(h, "old@x.com", archivedId);
        var customers = new FakeCustomerAudienceClient();
        customers.ArchivedIds.Add(archivedId);

        var units = (
            await AudienceResolver.ResolveAsync(
                Tenant,
                CampaignChannel.Email | CampaignChannel.Push,
                [h.List.Id],
                [],
                h.Contacts,
                h.Lists,
                customerClient: customers
            )
        ).Value;

        Assert.Equal(2, units.Count);
        Assert.All(units, u => Assert.Equal("customer_archived", u.SkipReason));
    }

    [Fact]
    public async Task An_incomplete_archived_lookup_stops_the_audience()
    {
        var h = new Harness();
        AddClientContact(h, "a@x.com", Guid.NewGuid());
        var customers = new FakeCustomerAudienceClient { ArchivedComplete = false };

        var result = await AudienceResolver.ResolveAsync(
            Tenant,
            CampaignChannel.Email,
            [h.List.Id],
            [],
            h.Contacts,
            h.Lists,
            customerClient: customers
        );

        Assert.Equal(CampaignRunErrors.AudienceIncomplete, result.Error);
    }

    [Fact]
    public async Task Email_plus_push_creates_units_in_both_channels()
    {
        var h = new Harness();
        h.AddContact("ext@x.com", "+18290000001");
        var customers = new FakeCustomerAudienceClient();
        customers.Seed("cli@x.com", "+18290000002");

        var units = (
            await AudienceResolver.ResolveAsync(
                Tenant,
                CampaignChannel.Email | CampaignChannel.Push,
                [h.List.Id],
                [new ManualAudienceEntry("manual@x.com", null)],
                h.Contacts,
                h.Lists,
                includeCustomers: true,
                customerClient: customers
            )
        ).Value;

        Assert.Equal(3, units.Count(u => u.Channel == CampaignChannel.Email));
        Assert.Equal(3, units.Count(u => u.Channel == CampaignChannel.Push));
        Assert.Single(units, u => u.Channel == CampaignChannel.Push && u.SkipReason is null);
    }
}

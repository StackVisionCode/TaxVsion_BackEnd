using BuildingBlocks.Results;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Options;
using TaxVision.Campaigns.Application.Campaigns.Channels;
using TaxVision.Campaigns.Application.Runs.Abstractions;
using TaxVision.Campaigns.Application.Runs.Audience;
using TaxVision.Campaigns.Application.Runs.Queries;
using TaxVision.Campaigns.Domain.Campaigns;
using TaxVision.Campaigns.Domain.ChannelControl;
using TaxVision.Campaigns.Domain.Contacts;
using TaxVision.Campaigns.Domain.FreeChannels;
using TaxVision.Campaigns.Infrastructure.Runs;
using TaxVision.Campaigns.Tests.Fakes;

namespace TaxVision.Campaigns.Tests.Application;

/// <summary>
/// Panel «Who will receive it»: por canal, seleccionados, elegibles y excluidos por motivo, con las exclusiones de
/// Campaigns y las de Notification. Los totales de siempre no cambian.
/// </summary>
public sealed class PreviewAudienceHandlerTests
{
    private static readonly Guid Tenant = Guid.NewGuid();
    private static readonly Guid Actor = Guid.NewGuid();

    private readonly FakeCampaignRepository _campaigns = new();
    private readonly FakeCampaignRunRepository _runs = new();
    private readonly FakeContactRepository _contacts = new();
    private readonly FakeContactListRepository _lists = new();
    private readonly FakeCustomerAudienceClient _customers = new();
    private readonly FakeCampaignChannelControlRepository _controls = new();
    private readonly FakeReachabilityClient _reachability = new();
    private readonly MemoryAudiencePreviewCache _cache = new(new MemoryCache(new MemoryCacheOptions()));
    private readonly ContactList _list;
    private bool _pushEnabled = true;
    private FreeChannelsMode _mode = FreeChannelsMode.Measure;
    private FreeChannelEntitlements _entitlements = FreeChannelEntitlements.Platform;

    public PreviewAudienceHandlerTests()
    {
        _list = ContactList.Create(Tenant, "L", null).Value;
        _lists.Seed(_list);
    }

    /// <summary>PB2: con límites aplicados, la fila Push marca que no alcanza la cuota del mes y cuánto queda.</summary>
    [Fact]
    public async Task With_enforced_limits_a_channel_over_its_quota_is_marked()
    {
        _mode = FreeChannelsMode.Enforce;
        _entitlements = FreeChannelEntitlements.Platform with { PushRecipients = 1 };
        var campaign = ReadyCampaign(CampaignChannel.Email | CampaignChannel.Push);
        SeedCustomer("a@x.com", null);
        SeedCustomer("b@x.com", null);

        var preview = (await PreviewAsync(campaign)).Value;

        var push = preview.ByChannel!.Single(c => c.Channel == "Push");
        Assert.Equal((true, 1L, 1L), (push.QuotaExceeded, push.QuotaRemaining, push.QuotaLimit));
        var email = preview.ByChannel!.Single(c => c.Channel == "Email");
        Assert.Equal((false, (long?)null), (email.QuotaExceeded, email.QuotaRemaining));
    }

    [Fact]
    public async Task While_limits_are_measured_the_quota_is_shown_but_not_marked()
    {
        _entitlements = FreeChannelEntitlements.Platform with { PushRecipients = 1 };
        var campaign = ReadyCampaign(CampaignChannel.Push);
        SeedCustomer("a@x.com", null);
        SeedCustomer("b@x.com", null);

        var push = (await PreviewAsync(campaign)).Value.ByChannel!.Single(c => c.Channel == "Push");

        Assert.Equal((false, 1L), (push.QuotaExceeded, push.QuotaRemaining));
    }

    [Fact]
    public async Task Counts_each_channel_with_its_exclusion_reasons()
    {
        var campaign = ReadyCampaign(CampaignChannel.Email | CampaignChannel.Sms | CampaignChannel.Push);
        var reachable = SeedCustomer("a@x.com", "+15550000001");
        var noDevice = SeedCustomer("b@x.com", null);
        var noAccount = SeedCustomer(null, "+15550000003");
        AddListContact("c@x.com").OptOut(CampaignChannel.Email);
        _reachability.Set(noDevice, push: "no_device");
        _reachability.Set(noAccount, push: "no_portal_account");

        var preview = (await PreviewAsync(campaign)).Value;

        Assert.Equal(3, preview.ByChannel!.Count);
        AssertChannel(preview, "Email", 4, 2, ("no_destination", 1), ("opted_out", 1));
        AssertChannel(preview, "Sms", 4, 2, ("no_destination", 2));
        AssertChannel(preview, "Push", 4, 1, ("no_customer_account", 1), ("no_device", 1), ("no_portal_account", 1));
        // Los totales de siempre (cotización del Wallet) no cambian.
        Assert.Equal((2L, 2L, 3L), (preview.Email, preview.Sms, preview.Push));
        Assert.Equal(1, _reachability.Calls);
        Assert.DoesNotContain(reachable, _reachability.Excluded);
    }

    [Fact]
    public async Task In_app_uses_its_own_reasons()
    {
        var campaign = ReadyCampaign(CampaignChannel.InApp);
        SeedCustomer("a@x.com", null);
        var off = SeedCustomer("b@x.com", null);
        _reachability.Set(off, inApp: "office_updates_inapp_off");

        var preview = (await PreviewAsync(campaign)).Value;

        AssertChannel(preview, "InApp", 2, 1, ("office_updates_inapp_off", 1));
    }

    [Fact]
    public async Task A_restricted_channel_excludes_everyone_on_it_without_asking_notification()
    {
        var campaign = ReadyCampaign(CampaignChannel.Email | CampaignChannel.Push);
        SeedCustomer("a@x.com", null);
        SeedCustomer("b@x.com", null);
        var control = CampaignChannelControl.Open(Tenant, CampaignChannel.Push, TestFreeChannelGuard.Noon).Value;
        control.SuspendForAbuse(
            ChannelControlReason.Create("abuse", null).Value,
            ChannelControlActor.System,
            TestFreeChannelGuard.Noon
        );
        _controls.Controls.Add(control);

        var preview = (await PreviewAsync(campaign)).Value;

        AssertChannel(preview, "Push", 2, 0, ("channel_blocked", 2));
        AssertChannel(preview, "Email", 2, 2);
        Assert.Equal(0, _reachability.Calls);
    }

    [Fact]
    public async Task A_switched_off_channel_is_reported_as_disabled()
    {
        _pushEnabled = false;
        var campaign = ReadyCampaign(CampaignChannel.Email | CampaignChannel.Push);
        SeedCustomer("a@x.com", null);

        var preview = (await PreviewAsync(campaign)).Value;

        AssertChannel(preview, "Push", 1, 0, ("channel_disabled", 1));
    }

    [Fact]
    public async Task Clients_over_the_frequency_cap_are_excluded_when_limits_are_enforced()
    {
        _mode = FreeChannelsMode.Enforce;
        var campaign = ReadyCampaign(CampaignChannel.Push);
        var capped = SeedCustomer("a@x.com", null);
        SeedCustomer("b@x.com", null);
        _runs.Runs.Add(
            FreeChannelRuns.Closed(Tenant, capped.ToString("N"), TestFreeChannelGuard.Noon, CampaignChannel.Push)
        );

        var preview = (await PreviewAsync(campaign)).Value;

        AssertChannel(preview, "Push", 2, 1, ("frequency_cap", 1));
        Assert.DoesNotContain(capped, _reachability.Asked);
    }

    [Fact]
    public async Task Without_notification_the_counts_stay_and_say_they_were_not_checked()
    {
        var campaign = ReadyCampaign(CampaignChannel.Email | CampaignChannel.Push);
        SeedCustomer("a@x.com", null);
        _reachability.Available = false;

        var preview = (await PreviewAsync(campaign)).Value;

        var push = preview.ByChannel!.Single(c => c.Channel == "Push");
        Assert.Equal((1, 1, false), (push.Selected, push.Eligible, push.EligibilityChecked));
        Assert.True(preview.ByChannel!.Single(c => c.Channel == "Email").EligibilityChecked);
    }

    [Fact]
    public async Task The_same_audience_is_served_from_the_cache()
    {
        var campaign = ReadyCampaign(CampaignChannel.Push);
        SeedCustomer("a@x.com", null);

        await PreviewAsync(campaign);
        await PreviewAsync(campaign);
        await PreviewAsync(campaign, includeCustomers: false, manualEmail: "m@x.com");

        Assert.Equal(1, _reachability.Calls);
    }

    private Task<Result<AudiencePreviewResponse>> PreviewAsync(
        Campaign campaign,
        bool includeCustomers = true,
        string? manualEmail = null
    )
    {
        var channels = new CampaignChannelAvailability(
            Options.Create(
                new CampaignChannelsOptions
                {
                    Push = new CampaignChannelSwitch { Enabled = _pushEnabled },
                    InApp = new CampaignChannelSwitch { Enabled = true },
                }
            )
        );
        var limits = TestFreeChannelGuard.Limits(_mode);
        return PreviewAudienceHandler.Handle(
            new PreviewAudienceQuery(
                Tenant,
                campaign.Id,
                [_list.Id],
                manualEmail is null ? [] : [new ManualAudienceEntry(manualEmail, null)],
                includeCustomers,
                TriggeredByUserId: Actor
            ),
            _campaigns,
            new CampaignAudienceService(
                _contacts,
                _lists,
                _customers,
                new FakeCampaignCustomerAssignmentReader(),
                Options.Create(new CampaignsVisibilityOptions())
            ),
            channels,
            new AudienceEligibilityPreview(
                channels,
                TestFreeChannelGuard.Create(_runs, _controls, _mode, pushEnabled: _pushEnabled, limits: limits),
                _reachability,
                new FakeFreeChannelLimitsReader(limits),
                TestFreeChannelQuota.Create(entitlements: _entitlements, mode: _mode)
            ),
            _cache,
            CancellationToken.None
        );
    }

    private static void AssertChannel(
        AudiencePreviewResponse preview,
        string channel,
        int selected,
        int eligible,
        params (string Reason, int Count)[] reasons
    )
    {
        var row = preview.ByChannel!.Single(c => c.Channel == channel);
        Assert.Equal((selected, eligible, selected - eligible), (row.Selected, row.Eligible, row.Excluded));
        Assert.Equal(
            reasons.OrderBy(r => r.Reason, StringComparer.Ordinal).ToList(),
            row.Reasons.Select(r => (r.Reason, r.Count)).OrderBy(r => r.Reason, StringComparer.Ordinal).ToList()
        );
    }

    private Campaign ReadyCampaign(CampaignChannel channels)
    {
        var campaign = Campaign
            .Create(Tenant, Actor, "Newsletter", channels, "body", "subj", CampaignPurpose.OfficeUpdate)
            .Value;
        campaign.MarkReady();
        _campaigns.Campaigns.Add(campaign);
        return campaign;
    }

    private Guid SeedCustomer(string? email, string? phone)
    {
        _customers.Seed(email, phone);
        return _customers.Members[^1].CustomerId;
    }

    private Contact AddListContact(string email)
    {
        var contact = Contact.Create(Tenant, null, email, null, ContactSource.Manual).Value;
        _contacts.Seed(contact);
        _list.AddMember(contact.Id);
        return contact;
    }

    /// <summary>Notification en memoria: por defecto todos alcanzables.</summary>
    private sealed class FakeReachabilityClient : ICampaignReachabilityClient
    {
        private readonly Dictionary<Guid, CustomerChannelReach> _reasons = [];

        public bool Available { get; set; } = true;
        public int Calls { get; private set; }
        public List<Guid> Asked { get; } = [];
        public IEnumerable<Guid> Excluded => _reasons.Keys;

        public void Set(Guid customerId, string? push = null, string? inApp = null) =>
            _reasons[customerId] = new CustomerChannelReach(push, inApp);

        public Task<CampaignReachabilityLookup> GetAsync(
            Guid tenantId,
            IReadOnlyCollection<Guid> customerIds,
            CampaignPurpose? purpose,
            int deviceMaxIdleDays,
            CancellationToken ct
        )
        {
            Calls++;
            Asked.AddRange(customerIds);
            if (!Available)
                return Task.FromResult(CampaignReachabilityLookup.Unavailable);
            var found = customerIds.ToDictionary(
                id => id,
                id => _reasons.TryGetValue(id, out var reach) ? reach : new CustomerChannelReach(null, null)
            );
            return Task.FromResult(new CampaignReachabilityLookup(found, true));
        }
    }
}

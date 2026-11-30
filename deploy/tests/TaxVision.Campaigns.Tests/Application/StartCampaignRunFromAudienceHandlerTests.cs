using BuildingBlocks.Messaging.CampaignsIntegrationEvents;
using BuildingBlocks.Results;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using TaxVision.Campaigns.Application.Campaigns.Channels;
using TaxVision.Campaigns.Application.Runs;
using TaxVision.Campaigns.Application.Runs.Abstractions;
using TaxVision.Campaigns.Application.Runs.Audience;
using TaxVision.Campaigns.Application.Runs.Commands;
using TaxVision.Campaigns.Application.Runs.Queries;
using TaxVision.Campaigns.Domain.Campaigns;
using TaxVision.Campaigns.Domain.Contacts;
using TaxVision.Campaigns.Domain.FreeChannels;
using TaxVision.Campaigns.Domain.Runs;
using TaxVision.Campaigns.Tests.Fakes;

namespace TaxVision.Campaigns.Tests.Application;

/// <summary>Arranque y vista previa desde audiencia: listas, manual y fuente "Clients" con su visibilidad.</summary>
public sealed class StartCampaignRunFromAudienceHandlerTests
{
    private static readonly Guid Tenant = Guid.NewGuid();
    private static readonly Guid Actor = Guid.NewGuid();

    private readonly FakeCampaignRepository _campaigns = new();
    private readonly FakeCampaignRunRepository _runs = new();
    private readonly FakeCampaignScheduleRepository _schedules = new();
    private readonly FakeContactRepository _contacts = new();
    private readonly FakeContactListRepository _lists = new();
    private readonly FakeCustomerAudienceClient _customers = new();
    private readonly FakeWalletSpendClient _wallet = new();
    private readonly FakeUnitOfWork _unitOfWork = new();
    private readonly FakeMessageBus _bus = new();
    private readonly Campaign _campaign;
    private readonly ContactList _list;
    private bool _visibilityEnabled;
    private bool _pushEnabled;
    private bool _inAppEnabled;

    public StartCampaignRunFromAudienceHandlerTests()
    {
        _campaign = ReadyCampaign(CampaignChannel.Email);
        _list = ContactList.Create(Tenant, "L", null).Value;
        _lists.Seed(_list);
        TestRunFlow.Route(
            _bus,
            _runs,
            _campaigns,
            _schedules,
            _unitOfWork,
            () => TestFreeChannelGuard.Create(_runs, pushEnabled: _pushEnabled, inAppEnabled: _inAppEnabled)
        );
    }

    private Campaign ReadyCampaign(CampaignChannel channels, CampaignPurpose purpose = CampaignPurpose.OfficeUpdate)
    {
        var campaign = Campaign.Create(Tenant, Actor, "Newsletter", channels, "body", "subj", purpose).Value;
        campaign.MarkReady();
        _campaigns.Campaigns.Add(campaign);
        return campaign;
    }

    private Contact AddContact(string email)
    {
        var contact = Contact.Create(Tenant, null, email, null, ContactSource.Manual).Value;
        _contacts.Seed(contact);
        _list.AddMember(contact.Id);
        return contact;
    }

    private StartCampaignRunFromAudienceCommand Command(
        IReadOnlyList<ManualAudienceEntry>? manual = null,
        bool includeCustomers = false,
        bool canViewAll = true,
        Guid? campaignId = null,
        string triggerKind = "Manual",
        string? bearer = null
    ) =>
        new(
            Tenant,
            campaignId ?? _campaign.Id,
            Actor,
            [_list.Id],
            manual ?? [],
            triggerKind,
            includeCustomers,
            CanViewAllCustomers: canViewAll,
            CallerBearerToken: bearer
        );

    private Task<Result<CampaignRunResponse>> StartAsync(StartCampaignRunFromAudienceCommand command) =>
        StartCampaignRunFromAudienceHandler.Handle(
            command,
            _campaigns,
            Audience(),
            new CampaignRunStarter(
                _wallet,
                _campaigns,
                new FakeCorrelationContext(),
                new FakeTenantEntitlementModulesReader(),
                NullLogger<CampaignRunStarter>.Instance
            ),
            _bus,
            CancellationToken.None
        );

    private Task<Result<AudiencePreviewResponse>> PreviewAsync(PreviewAudienceQuery query) =>
        PreviewAudienceHandler.Handle(
            query,
            _campaigns,
            Audience(),
            Channels(),
            new AudienceEligibilityPreview(
                Channels(),
                TestFreeChannelGuard.Create(_runs, pushEnabled: _pushEnabled, inAppEnabled: _inAppEnabled),
                new AllReachableClient(),
                new FakeFreeChannelLimitsReader(TestFreeChannelGuard.Limits(FreeChannelsMode.Measure)),
                TestFreeChannelQuota.Create()
            ),
            new NoPreviewCache(),
            CancellationToken.None
        );

    /// <summary>Notification en memoria: todos alcanzables.</summary>
    private sealed class AllReachableClient : ICampaignReachabilityClient
    {
        public Task<CampaignReachabilityLookup> GetAsync(
            Guid tenantId,
            IReadOnlyCollection<Guid> customerIds,
            CampaignPurpose? purpose,
            int deviceMaxIdleDays,
            CancellationToken ct
        ) =>
            Task.FromResult(
                new CampaignReachabilityLookup(
                    customerIds.ToDictionary(id => id, _ => new CustomerChannelReach(null, null)),
                    true
                )
            );
    }

    private sealed class NoPreviewCache : IAudiencePreviewCache
    {
        public Task<Result<AudiencePreviewResponse>> GetOrComputeAsync(
            string key,
            Func<Task<Result<AudiencePreviewResponse>>> compute
        ) => compute();
    }

    private CampaignAudienceService Audience() =>
        new(
            _contacts,
            _lists,
            _customers,
            new FakeCampaignCustomerAssignmentReader(),
            Options.Create(new CampaignsVisibilityOptions { Enabled = _visibilityEnabled })
        );

    private CampaignChannelAvailability Channels() =>
        new(
            Options.Create(
                new CampaignChannelsOptions
                {
                    Push = new CampaignChannelSwitch { Enabled = _pushEnabled },
                    InApp = new CampaignChannelSwitch { Enabled = _inAppEnabled },
                }
            )
        );

    [Fact]
    public async Task Unknown_campaign_is_rejected_without_a_run()
    {
        var result = await StartAsync(Command(campaignId: Guid.NewGuid()));

        Assert.Equal(CampaignErrors.NotFound, result.Error);
        Assert.Empty(_runs.Runs);
    }

    [Fact]
    public async Task Archived_campaign_is_rejected_without_a_run()
    {
        _campaign.Archive();

        var result = await StartAsync(Command());

        Assert.Equal(CampaignErrors.Archived, result.Error);
        Assert.Empty(_runs.Runs);
    }

    [Fact]
    public async Task List_and_manual_entries_become_one_run_with_one_dispatch_per_unit()
    {
        AddContact("ana@x.com");

        var result = await StartAsync(Command(manual: [new ManualAudienceEntry("beto@x.com", null)], bearer: "token"));

        Assert.True(result.IsSuccess);
        var run = Assert.Single(_runs.Runs);
        Assert.Equal("Manual", run.TriggerKind);
        Assert.Equal(Actor, run.TriggeredByUserId);
        Assert.Equal(CampaignRunStatus.Dispatching, run.Status);
        Assert.Equal([run.Id], _wallet.ReservedReferences);
        Assert.Equal("token", _wallet.LastCallerBearerToken);
        Assert.Equal(2, _bus.OfType<CampaignDispatchRequestedIntegrationEvent>().Count());
    }

    [Fact]
    public async Task The_trigger_kind_of_the_command_reaches_the_run()
    {
        AddContact("ana@x.com");

        await StartAsync(Command(triggerKind: "Api"));

        Assert.Equal("Api", Assert.Single(_runs.Runs).TriggerKind);
    }

    [Fact]
    public async Task An_actor_who_sees_all_reaches_every_active_client()
    {
        _visibilityEnabled = true;
        _customers.Seed("cli@x.com", null);

        await StartAsync(Command(includeCustomers: true));

        Assert.Equal(1, Assert.Single(_runs.Runs).RecipientCount);
    }

    [Fact]
    public async Task With_visibility_on_an_actor_only_reaches_assigned_clients()
    {
        _visibilityEnabled = true;
        AddContact("ana@x.com");
        _customers.Seed("cli@x.com", null);

        await StartAsync(Command(includeCustomers: true, canViewAll: false));

        Assert.Equal(1, Assert.Single(_runs.Runs).RecipientCount);
        Assert.Equal("ana@x.com", Assert.Single(Assert.Single(_runs.Runs).Recipients).Email);
    }

    [Fact]
    public async Task An_incomplete_directory_stops_the_run_before_the_wallet()
    {
        _customers.IsComplete = false;

        var result = await StartAsync(Command(includeCustomers: true));

        Assert.Equal(CampaignRunErrors.AudienceIncomplete, result.Error);
        Assert.Empty(_runs.Runs);
        Assert.Empty(_wallet.ReservedReferences);
    }

    [Fact]
    public async Task Preview_counts_recipients_and_units_without_opening_a_run()
    {
        AddContact("ana@x.com");
        _customers.Seed("cli@x.com", null);

        var preview = await PreviewAsync(new PreviewAudienceQuery(Tenant, _campaign.Id, [_list.Id], [], true));

        Assert.Equal(2, preview.Value.RecipientCount);
        Assert.Equal(2, preview.Value.Email);
        Assert.Empty(_runs.Runs);
    }

    [Fact]
    public async Task Preview_applies_the_same_visibility_as_the_run()
    {
        _visibilityEnabled = true;
        _customers.Seed("cli@x.com", null);

        var preview = await PreviewAsync(
            new PreviewAudienceQuery(
                Tenant,
                _campaign.Id,
                [],
                [],
                IncludeCustomers: true,
                CanViewAllCustomers: false,
                TriggeredByUserId: Actor
            )
        );

        Assert.Equal(0, preview.Value.RecipientCount);
    }

    [Fact]
    public async Task Preview_of_an_unknown_campaign_fails()
    {
        var preview = await PreviewAsync(new PreviewAudienceQuery(Tenant, Guid.NewGuid(), [], []));

        Assert.Equal(CampaignErrors.NotFound, preview.Error);
    }

    [Fact]
    public async Task A_draft_campaign_is_not_sent()
    {
        AddContact("ana@x.com");
        var draft = Campaign
            .Create(Tenant, Actor, "Draft", CampaignChannel.Email, "body", "subj", CampaignPurpose.OfficeUpdate)
            .Value;
        _campaigns.Campaigns.Add(draft);

        var result = await StartAsync(Command(campaignId: draft.Id));

        Assert.Equal(CampaignErrors.NotReady, result.Error);
        Assert.Empty(_runs.Runs);
    }

    [Fact]
    public async Task Push_is_rejected_while_the_channel_is_disabled()
    {
        var push = ReadyCampaign(CampaignChannel.Email | CampaignChannel.Push);
        _customers.Seed("cli@x.com", null);

        var result = await StartAsync(Command(includeCustomers: true, campaignId: push.Id));

        Assert.Equal("Campaign.Channel.Disabled", result.Error.Code);
        Assert.Equal("Push", result.Error.Params!["channel"]);
        Assert.Empty(_runs.Runs);
    }

    [Fact]
    public async Task In_app_is_rejected_while_the_channel_is_disabled()
    {
        var inApp = ReadyCampaign(CampaignChannel.Email | CampaignChannel.InApp);
        _customers.Seed("cli@x.com", null);

        var result = await StartAsync(Command(includeCustomers: true, campaignId: inApp.Id));

        Assert.Equal("Campaign.Channel.Disabled", result.Error.Code);
        Assert.Equal("InApp", result.Error.Params!["channel"]);
        Assert.Empty(_runs.Runs);
    }

    [Fact]
    public async Task Preview_counts_no_in_app_units_while_the_channel_is_disabled()
    {
        var inApp = ReadyCampaign(CampaignChannel.Email | CampaignChannel.InApp);
        _customers.Seed("cli@x.com", null);

        var preview = await PreviewAsync(new PreviewAudienceQuery(Tenant, inApp.Id, [], [], IncludeCustomers: true));

        Assert.Equal((1L, 0L), (preview.Value.Email, preview.Value.InApp));
    }

    [Fact]
    public async Task Push_to_clients_dispatches_one_customer_unit_each_without_charging()
    {
        _pushEnabled = true;
        var push = ReadyCampaign(CampaignChannel.Push, CampaignPurpose.Promotion);
        _customers.Seed("cli@x.com", null);
        var customerId = _customers.Members[0].CustomerId;

        var result = await StartAsync(Command(includeCustomers: true, campaignId: push.Id));

        Assert.True(result.IsSuccess);
        var dispatch = Assert.Single(_bus.OfType<CampaignDispatchRequestedIntegrationEvent>());
        Assert.Equal("Push", dispatch.Channel);
        Assert.Equal(customerId.ToString("N"), dispatch.ContactRef);
        Assert.Equal("Customer", dispatch.RecipientKind);
        Assert.Equal("Promotion", dispatch.Purpose);
        Assert.Equal($"campaign-{dispatch.RunId:N}", dispatch.CollapseKey);
        Assert.Empty(_wallet.ReservedReferences);
    }

    [Fact]
    public async Task Skipped_units_are_not_reserved_in_the_wallet()
    {
        AddContact("ana@x.com");
        AddContact("beto@x.com").OptOut(CampaignChannel.Email);

        var result = await StartAsync(Command());

        Assert.True(result.IsSuccess);
        Assert.Equal(new WalletUnitCounts(1, 0, 0, 0), _wallet.LastUnits);
        Assert.Equal(2, Assert.Single(_runs.Runs).RecipientCount);
        Assert.Single(_bus.OfType<CampaignDispatchRequestedIntegrationEvent>());
    }

    [Fact]
    public async Task Preview_counts_only_the_units_that_will_be_sent()
    {
        AddContact("ana@x.com");
        AddContact("beto@x.com").OptOut(CampaignChannel.Email);

        var preview = await PreviewAsync(new PreviewAudienceQuery(Tenant, _campaign.Id, [_list.Id], []));

        Assert.Equal(1, preview.Value.RecipientCount);
        Assert.Equal(1, preview.Value.Email);
    }

    [Fact]
    public async Task Preview_counts_in_app_units_per_client()
    {
        _inAppEnabled = true;
        var inApp = ReadyCampaign(CampaignChannel.Push | CampaignChannel.InApp);
        _customers.Seed("cli@x.com", null);
        _customers.Seed("otro@x.com", null);

        var preview = await PreviewAsync(new PreviewAudienceQuery(Tenant, inApp.Id, [], [], IncludeCustomers: true));

        Assert.Equal((2L, 0L), (preview.Value.InApp, preview.Value.Push));
    }

    [Fact]
    public async Task In_app_to_clients_dispatches_with_its_expiry()
    {
        _inAppEnabled = true;
        var inApp = ReadyCampaign(CampaignChannel.InApp);
        _customers.Seed("cli@x.com", null);

        var result = await StartAsync(Command(includeCustomers: true, campaignId: inApp.Id));

        Assert.True(result.IsSuccess);
        var dispatch = Assert.Single(_bus.OfType<CampaignDispatchRequestedIntegrationEvent>());
        Assert.Equal(
            ("InApp", "Customer", "OfficeUpdate"),
            (dispatch.Channel, dispatch.RecipientKind, dispatch.Purpose)
        );
        Assert.NotNull(dispatch.ExpiresAtUtc);
        Assert.Empty(_wallet.ReservedReferences);
    }
}

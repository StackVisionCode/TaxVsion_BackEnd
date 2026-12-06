using BuildingBlocks.ActorTypeAuthorization;
using BuildingBlocks.Messaging.SubscriptionIntegrationEvents;
using BuildingBlocks.Web.ActorTypeAuthorization;
using Microsoft.Extensions.Caching.Memory;
using TaxVision.Connectors.Api.Controllers;
using TaxVision.Connectors.Application.Accounts.QuotaPolicy;
using TaxVision.Connectors.Domain.Accounts;
using TaxVision.Connectors.Infrastructure.Accounts;
using TaxVision.Connectors.Tests.OAuth;
using TaxVision.Connectors.Tests.TestDoubles;

namespace TaxVision.Connectors.Tests.Accounts;

/// <summary>
/// PlatformAdmin consulta y cambia el modo del tope de buzones sin redesplegar; el cambio invalida la caché local.
/// </summary>
public sealed class MailboxQuotaPolicyHandlerTests
{
    private static readonly Guid Admin = Guid.NewGuid();
    private readonly InMemoryMailboxQuotaPolicies _policies = new();
    private readonly FakeUnitOfWork _unitOfWork = new();
    private readonly SettableClock _clock = new();
    private readonly TaxVision.Connectors.Tests.OAuth.FakeMessageBus _bus = new();

    private Task<BuildingBlocks.Results.Result<MailboxQuotaPolicyResponse>> ChangeAsync(
        string? reason,
        MailboxCapacityMode mode,
        BuildingBlocks.Messaging.PlatformIntegrationEvents.PlatformOperatorStamp? stamp = null
    ) =>
        ChangeMailboxQuotaPolicyHandler.Handle(
            new ChangeMailboxQuotaPolicyCommand(reason, Admin, mode, Operator: stamp),
            _policies,
            _unitOfWork,
            _bus,
            _clock,
            CancellationToken.None
        );

    // V2-F2-L07: con el sello del operador queda un registro con el modo antes y después y el motivo.
    [Fact]
    public async Task A_stamped_change_records_one_operator_audit()
    {
        await ChangeAsync("Back to measuring", MailboxCapacityMode.Measure, OperatorStamps.Operator);

        var audit = OperatorStamps.SingleAudit(_bus.Published);
        Assert.Equal(
            ("connectors.mailbox_quota_policy_changed", "MailboxQuotaPolicy", "Back to measuring"),
            (audit.Action, audit.ResourceType, audit.Reason)
        );
        Assert.Contains("Enforce", audit.BeforeJson);
        Assert.Contains("Measure", audit.AfterJson);
    }

    [Fact]
    public async Task Without_a_stamp_no_operator_audit_is_recorded()
    {
        await ChangeAsync("Back to measuring", MailboxCapacityMode.Measure);

        OperatorStamps.NoAudit(_bus.Published);
    }

    // Inv. 08 F3: cambiar el modo avisa a Subscription, que no publica add-ons de un cupo sin hacer cumplir.
    [Fact]
    public async Task A_mode_change_announces_the_mailbox_quota_mode()
    {
        await ChangeAsync("Back to measuring", MailboxCapacityMode.Measure);

        var notice = Assert.Single(_bus.Published.OfType<QuotaEnforcementModeChangedIntegrationEvent>());
        Assert.Equal(
            ("email.max_connected_mailboxes", "Connectors", "Measure", _clock.Now),
            (notice.Key, notice.OwnerContext, notice.Mode, notice.ChangedAtUtc)
        );
    }

    [Fact]
    public async Task At_startup_the_source_announces_enforce_until_someone_changes_it()
    {
        var source = new MailboxQuotaModeSource(_policies);

        Assert.Equal("Enforce", Assert.Single(await source.CurrentAsync(CancellationToken.None)).Mode);
    }

    [Fact]
    public async Task Without_a_stored_policy_the_query_returns_enforce()
    {
        var policy = await GetMailboxQuotaPolicyHandler.Handle(
            new GetMailboxQuotaPolicyQuery(),
            _policies,
            CancellationToken.None
        );

        Assert.Equal("Enforce", policy.Mode);
        Assert.Null(policy.UpdatedAtUtc);
    }

    [Fact]
    public async Task The_first_change_seeds_the_policy_and_saves_once()
    {
        var result = await ChangeAsync("Back to measuring", MailboxCapacityMode.Measure);

        Assert.True(result.IsSuccess);
        Assert.Equal("Measure", result.Value.Mode);
        var stored = Assert.Single(_policies.Policies);
        Assert.IsType<MailboxQuotaPolicyChangedDomainEvent>(Assert.Single(stored.DomainEvents));
        Assert.Equal(1, _unitOfWork.SaveChangesCallCount);
    }

    [Fact]
    public async Task A_change_without_reason_is_rejected_before_touching_the_policy()
    {
        var result = await ChangeAsync(" ", MailboxCapacityMode.Measure);

        Assert.Equal(MailboxQuotaPolicyErrors.ReasonRequired, result.Error);
        Assert.Empty(_policies.Policies);
        Assert.Equal(0, _unitOfWork.SaveChangesCallCount);
    }

    [Fact]
    public async Task The_history_lists_the_changes_newest_first()
    {
        await ChangeAsync("First", MailboxCapacityMode.Measure);
        _clock.Now = _clock.Now.AddHours(1);
        await ChangeAsync("Second", MailboxCapacityMode.Off);

        var history = await ListMailboxQuotaPolicyChangesHandler.Handle(
            new ListMailboxQuotaPolicyChangesQuery(50),
            _policies,
            CancellationToken.None
        );

        Assert.Equal(["Second", "First"], history.Select(h => h.Reason));
        Assert.Equal(("Measure", "Off"), (history[0].Before, history[0].After));
    }

    [Fact]
    public async Task The_reader_caches_the_mode_until_the_change_event_invalidates_it()
    {
        var reader = new CachedMailboxQuotaModeReader(_policies, new MemoryCache(new MemoryCacheOptions()));
        Assert.Equal(MailboxCapacityMode.Enforce, await reader.GetAsync(CancellationToken.None));

        await ChangeAsync("Back to measuring", MailboxCapacityMode.Measure);
        var stale = await reader.GetAsync(CancellationToken.None);
        await MailboxQuotaPolicyChangedDomainEventHandler.Handle(
            (MailboxQuotaPolicyChangedDomainEvent)_policies.Policies.Single().DomainEvents.Single(),
            reader
        );

        Assert.Equal(MailboxCapacityMode.Enforce, stale);
        Assert.Equal(MailboxCapacityMode.Measure, await reader.GetAsync(CancellationToken.None));
        Assert.Equal(2, _policies.ModeReads);
    }

    [Fact]
    public void Only_platform_admins_reach_the_policy_endpoint()
    {
        var declared = typeof(MailboxQuotaPolicyController)
            .GetCustomAttributes(typeof(AllowActorTypesAttribute), inherit: true)
            .Cast<AllowActorTypesAttribute>();

        Assert.Equal([ActorType.PlatformAdmin], Assert.Single(declared).ActorTypes);
    }

    private sealed class SettableClock : TimeProvider
    {
        public DateTime Now { get; set; } = new(2026, 11, 30, 12, 0, 0, DateTimeKind.Utc);

        public override DateTimeOffset GetUtcNow() => new(Now, TimeSpan.Zero);
    }
}

/// <summary>Política del tope de buzones en memoria (sin fila = Enforce).</summary>
internal sealed class InMemoryMailboxQuotaPolicies : IMailboxQuotaPolicyRepository
{
    public List<MailboxQuotaPolicy> Policies { get; } = [];

    public int ModeReads { get; private set; }

    public Task<MailboxQuotaPolicy?> GetAsync(CancellationToken ct) => Task.FromResult(Policies.FirstOrDefault());

    public Task<MailboxCapacityMode?> GetModeAsync(CancellationToken ct)
    {
        ModeReads++;
        return Task.FromResult(Policies.FirstOrDefault()?.Mode);
    }

    public Task<IReadOnlyList<MailboxQuotaPolicyChange>> ListChangesAsync(int take, CancellationToken ct) =>
        Task.FromResult<IReadOnlyList<MailboxQuotaPolicyChange>>(
            Policies.SelectMany(p => p.Changes).OrderByDescending(c => c.AtUtc).Take(take).ToList()
        );

    public Task AddAsync(MailboxQuotaPolicy policy, CancellationToken ct)
    {
        Policies.Add(policy);
        return Task.CompletedTask;
    }
}

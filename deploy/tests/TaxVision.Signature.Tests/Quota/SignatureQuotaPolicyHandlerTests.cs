using BuildingBlocks.ActorTypeAuthorization;
using BuildingBlocks.Messaging.SubscriptionIntegrationEvents;
using BuildingBlocks.Web.ActorTypeAuthorization;
using Microsoft.Extensions.Caching.Memory;
using TaxVision.Signature.Api.Controllers;
using TaxVision.Signature.Application.Quota.Policy;
using TaxVision.Signature.Domain.Quota;
using TaxVision.Signature.Infrastructure.Quota;
using TaxVision.Signature.Tests.Application.Offboarding;
using TaxVision.Signature.Tests.Delivery;

namespace TaxVision.Signature.Tests.Quota;

/// <summary>
/// PlatformAdmin consulta y cambia el modo de la cuota de firmas sin redesplegar; el cambio invalida la caché local.
/// </summary>
public sealed class SignatureQuotaPolicyHandlerTests
{
    private static readonly Guid Admin = Guid.NewGuid();
    private readonly InMemorySignatureQuotaPolicies _policies = new();
    private readonly CountingUnitOfWork _unitOfWork = new();
    private readonly CapturingBus _bus = new();
    private readonly FixedClock _clock = new(SignatureQuotaHarness.Noon);

    private Task<BuildingBlocks.Results.Result<SignatureQuotaPolicyResponse>> ChangeAsync(
        string? reason,
        SignatureQuotaMode mode
    ) =>
        ChangeSignatureQuotaPolicyHandler.Handle(
            new ChangeSignatureQuotaPolicyCommand(reason, Admin, mode),
            _policies,
            _unitOfWork,
            _bus,
            _clock,
            CancellationToken.None
        );

    [Fact]
    public async Task Without_a_stored_policy_the_query_returns_enforce()
    {
        var policy = await GetSignatureQuotaPolicyHandler.Handle(
            new GetSignatureQuotaPolicyQuery(),
            _policies,
            CancellationToken.None
        );

        Assert.Equal("Enforce", policy.Mode);
        Assert.Null(policy.UpdatedAtUtc);
    }

    [Fact]
    public async Task The_first_change_seeds_the_policy_saves_and_publishes_the_event()
    {
        var result = await ChangeAsync("Back to measuring", SignatureQuotaMode.Measure);

        Assert.True(result.IsSuccess);
        Assert.Equal("Measure", result.Value.Mode);
        Assert.Equal(SignatureQuotaMode.Measure, Assert.Single(_policies.Policies).Mode);
        Assert.Equal(1, _unitOfWork.Saves);
        Assert.Single(_bus.Messages.OfType<SignatureQuotaPolicyChangedDomainEvent>());
    }

    // Inv. 08 F3: al arrancar se anuncia el modo vigente; sin fila, el aprobado (Enforce).
    [Fact]
    public async Task At_startup_the_source_announces_enforce_until_someone_changes_it()
    {
        var source = new SignatureQuotaModeSource(_policies);

        var before = Assert.Single(await source.CurrentAsync(CancellationToken.None));
        await ChangeAsync("Back to measuring", SignatureQuotaMode.Measure);
        var after = Assert.Single(await source.CurrentAsync(CancellationToken.None));

        Assert.Equal(("signature.requests_per_period", "Enforce"), (before.Key, before.Mode));
        Assert.Equal(("Measure", SignatureQuotaHarness.Noon), (after.Mode, after.ChangedAtUtc));
    }

    // Inv. 08 F3: el cambio también avisa a Subscription por el outbox, con la hora del cambio.
    [Fact]
    public async Task A_change_announces_the_new_mode_of_the_signature_quota()
    {
        await ChangeAsync("Back to measuring", SignatureQuotaMode.Measure);

        var notice = Assert.Single(_bus.Messages.OfType<QuotaEnforcementModeChangedIntegrationEvent>());
        Assert.Equal(
            ("signature.requests_per_period", "Signature", "Measure", SignatureQuotaHarness.Noon),
            (notice.Key, notice.OwnerContext, notice.Mode, notice.ChangedAtUtc)
        );
        Assert.Equal(BuildingBlocks.Tenancy.PlatformTenant.Id, notice.TenantId);
    }

    [Fact]
    public async Task A_change_without_reason_is_rejected_before_touching_the_policy()
    {
        var result = await ChangeAsync(null, SignatureQuotaMode.Measure);

        Assert.Equal(SignatureQuotaPolicyErrors.ReasonRequired, result.Error);
        Assert.Empty(_policies.Policies);
        Assert.Equal(0, _unitOfWork.Saves);
    }

    [Fact]
    public async Task The_history_lists_the_changes_newest_first()
    {
        await ChangeAsync("First", SignatureQuotaMode.Measure);
        _clock.NowUtc = _clock.NowUtc.AddHours(1);
        await ChangeAsync("Second", SignatureQuotaMode.Off);

        var history = await ListSignatureQuotaPolicyChangesHandler.Handle(
            new ListSignatureQuotaPolicyChangesQuery(50),
            _policies,
            CancellationToken.None
        );

        Assert.Equal(["Second", "First"], history.Select(h => h.Reason));
        Assert.Equal(("Measure", "Off"), (history[0].Before, history[0].After));
    }

    [Fact]
    public async Task The_reader_caches_the_mode_until_the_change_event_invalidates_it()
    {
        var reader = new CachedSignatureQuotaModeReader(_policies, new MemoryCache(new MemoryCacheOptions()));
        Assert.Equal(SignatureQuotaMode.Enforce, await reader.GetAsync(CancellationToken.None));

        await ChangeAsync("Back to measuring", SignatureQuotaMode.Measure);
        var stale = await reader.GetAsync(CancellationToken.None);
        await SignatureQuotaPolicyChangedDomainEventHandler.Handle(
            _bus.Messages.OfType<SignatureQuotaPolicyChangedDomainEvent>().Single(),
            reader
        );

        Assert.Equal(SignatureQuotaMode.Enforce, stale);
        Assert.Equal(SignatureQuotaMode.Measure, await reader.GetAsync(CancellationToken.None));
        Assert.Equal(2, _policies.ModeReads);
    }

    [Fact]
    public void Only_platform_admins_reach_the_policy_endpoint()
    {
        var declared = typeof(SignatureQuotaPolicyController)
            .GetCustomAttributes(typeof(AllowActorTypesAttribute), inherit: true)
            .Cast<AllowActorTypesAttribute>();

        Assert.Equal([ActorType.PlatformAdmin], Assert.Single(declared).ActorTypes);
    }
}

/// <summary>Política de la cuota de firmas en memoria (sin fila = Enforce).</summary>
internal sealed class InMemorySignatureQuotaPolicies : ISignatureQuotaPolicyRepository
{
    public List<SignatureQuotaPolicy> Policies { get; } = [];

    public int ModeReads { get; private set; }

    public Task<SignatureQuotaPolicy?> GetAsync(CancellationToken ct) => Task.FromResult(Policies.FirstOrDefault());

    public Task<SignatureQuotaMode?> GetModeAsync(CancellationToken ct)
    {
        ModeReads++;
        return Task.FromResult(Policies.FirstOrDefault()?.Mode);
    }

    public Task<IReadOnlyList<SignatureQuotaPolicyChange>> ListChangesAsync(int take, CancellationToken ct) =>
        Task.FromResult<IReadOnlyList<SignatureQuotaPolicyChange>>(
            Policies.SelectMany(p => p.Changes).OrderByDescending(c => c.AtUtc).Take(take).ToList()
        );

    public Task AddAsync(SignatureQuotaPolicy policy, CancellationToken ct)
    {
        Policies.Add(policy);
        return Task.CompletedTask;
    }
}

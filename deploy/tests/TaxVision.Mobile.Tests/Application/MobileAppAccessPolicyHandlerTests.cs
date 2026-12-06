using BuildingBlocks.Messaging.PlatformIntegrationEvents;
using BuildingBlocks.Messaging.SubscriptionIntegrationEvents;
using BuildingBlocks.Results;
using BuildingBlocks.Tenancy;
using Microsoft.EntityFrameworkCore;
using TaxVision.Mobile.Application.Access.Policy;
using TaxVision.Mobile.Domain.Access;
using TaxVision.Mobile.Infrastructure.Persistence;
using TaxVision.Mobile.Infrastructure.Persistence.Repositories;
using TaxVision.Mobile.Tests.TestDoubles;

namespace TaxVision.Mobile.Tests.Application;

/// <summary>PlatformAdmin consulta y cambia el interruptor de la app del cliente sin redesplegar.</summary>
public sealed class MobileAppAccessPolicyHandlerTests : IDisposable
{
    private static readonly Guid Admin = Guid.NewGuid();
    private readonly (Wolverine.IMessageBus Bus, RecordingBus Recorder) _bus = RecordingBus.Create();
    private readonly FixedClock _clock = new(new DateTime(2026, 11, 30, 12, 0, 0, DateTimeKind.Utc));
    private readonly MobileDbContext _db = new(
        new DbContextOptionsBuilder<MobileDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options,
        new NoTenant()
    );

    public void Dispose() => _db.Dispose();

    [Fact]
    public async Task Without_a_stored_policy_the_query_returns_enforce()
    {
        var policy = await GetMobileAppAccessPolicyHandler.Handle(new(), Policies(), default);

        Assert.Equal("Enforce", policy.Mode);
        Assert.Null(policy.UpdatedAtUtc);
    }

    [Fact]
    public async Task The_first_change_seeds_and_saves_the_policy()
    {
        var result = await ChangeAsync("Measure first", MobileAppAccessMode.Measure);

        Assert.True(result.IsSuccess);
        Assert.Equal("Measure", result.Value.Mode);
        _db.ChangeTracker.Clear();
        var stored = await _db.MobileAppAccessPolicies.Include(p => p.Changes).SingleAsync();
        Assert.Equal(MobileAppAccessMode.Measure, stored.Mode);
        Assert.Single(stored.Changes);
    }

    [Fact]
    public async Task A_change_without_reason_is_rejected_before_touching_the_policy()
    {
        var result = await ChangeAsync(null, MobileAppAccessMode.Off);

        Assert.Equal(MobileAppAccessPolicyErrors.ReasonRequired, result.Error);
        Assert.Empty(await _db.MobileAppAccessPolicies.ToListAsync());
    }

    // V2-F2-L07: con el sello del operador queda un registro con el modo antes y después y el motivo.
    [Fact]
    public async Task A_stamped_change_records_one_operator_audit_after_saving()
    {
        var savedBeforePublish = false;
        _bus.Recorder.OnPublish = _ => savedBeforePublish = _db.MobileAppAccessPolicies.Any();

        await ChangeAsync("Measure first", MobileAppAccessMode.Measure, OperatorStamps.Operator);

        var audit = OperatorStamps.SingleAudit(_bus.Recorder.Published);
        Assert.Equal(
            ("mobile.app_access_policy_changed", "MobileAppAccessPolicy", "Measure first"),
            (audit.Action, audit.ResourceType, audit.Reason)
        );
        Assert.Contains("Enforce", audit.BeforeJson);
        Assert.Contains("Measure", audit.AfterJson);
        Assert.True(savedBeforePublish);
    }

    [Fact]
    public async Task Without_a_stamp_no_operator_audit_is_recorded()
    {
        await ChangeAsync("Measure first", MobileAppAccessMode.Measure);

        OperatorStamps.NoAudit(_bus.Recorder.Published);
    }

    // Como los demás cupos: el modo nuevo va a la proyección de Subscription después de guardar.
    [Fact]
    public async Task A_change_announces_the_new_mode_after_saving()
    {
        var savedBeforePublish = false;
        _bus.Recorder.OnPublish = _ => savedBeforePublish = _db.MobileAppAccessPolicies.Any();

        await ChangeAsync("Measure first", MobileAppAccessMode.Measure);

        var announced = Assert.Single(_bus.Recorder.Published.OfType<QuotaEnforcementModeChangedIntegrationEvent>());
        Assert.Equal(
            ("access.client_mobile", "Mobile", "Measure", _clock.UtcNow),
            (announced.Key, announced.OwnerContext, announced.Mode, announced.ChangedAtUtc)
        );
        Assert.True(savedBeforePublish);
    }

    [Fact]
    public async Task The_mode_source_announces_enforce_without_a_stored_policy_and_the_stored_mode_after_a_change()
    {
        var source = new MobileQuotaModeSource(Policies());
        var initial = Assert.Single(await source.CurrentAsync(default));

        await ChangeAsync("Measure first", MobileAppAccessMode.Measure);
        var changed = Assert.Single(await source.CurrentAsync(default));

        Assert.Equal(("access.client_mobile", "Mobile", "Enforce"), (initial.Key, initial.OwnerContext, initial.Mode));
        Assert.Equal(("Measure", _clock.UtcNow), (changed.Mode, changed.ChangedAtUtc));
    }

    [Fact]
    public async Task The_history_lists_the_changes_newest_first()
    {
        await ChangeAsync("First", MobileAppAccessMode.Measure);
        _clock.UtcNow = _clock.UtcNow.AddHours(1);
        await ChangeAsync("Second", MobileAppAccessMode.Off);

        var history = await ListMobileAppAccessPolicyChangesHandler.Handle(new(50), Policies(), default);

        Assert.Equal(["Second", "First"], history.Select(c => c.Reason));
    }

    private Task<Result<MobileAppAccessPolicyResponse>> ChangeAsync(
        string? reason,
        MobileAppAccessMode mode,
        PlatformOperatorStamp? stamp = null
    ) =>
        ChangeMobileAppAccessPolicyHandler.Handle(
            new(reason, Admin, mode, stamp),
            Policies(),
            _db,
            _bus.Bus,
            _clock,
            default
        );

    private MobileAppAccessPolicyRepository Policies() => new(_db);

    private sealed class FixedClock(DateTime utcNow) : TimeProvider
    {
        public DateTime UtcNow { get; set; } = utcNow;

        public override DateTimeOffset GetUtcNow() => new(UtcNow);
    }

    private sealed class NoTenant : ITenantContext
    {
        public Guid TenantId => Guid.Empty;
        public bool HasTenant => false;

        public void SetTenant(Guid id) { }
    }
}

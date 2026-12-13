using BuildingBlocks.Common;
using BuildingBlocks.Messaging.AuthIntegrationEvents;
using BuildingBlocks.Tenancy;
using TaxVision.Auth.Application.Abstractions;
using TaxVision.Auth.Application.Platform.SecurityAlerts;
using TaxVision.Auth.Domain.Ownership;
using TaxVision.Auth.Domain.Platform;
using TaxVision.Auth.Domain.Roles;

namespace TaxVision.Auth.Tests.Application;

/// <summary>
/// SP-37: el barrido convierte los hechos en alertas según la política, y cada alerta se guarda y avisa una sola vez.
/// </summary>
public sealed class SecurityAlertSweepTests
{
    private static readonly DateTime Now = new(2026, 12, 11, 12, 0, 0, DateTimeKind.Utc);
    private static readonly Guid Office = Guid.NewGuid();

    private sealed class FakeSignals : ISecurityAlertSignals
    {
        public List<SecuritySubjectCount> ByAccount { get; } = [];
        public List<SecuritySubjectCount> ByIp { get; } = [];
        public List<SecuritySubjectCount> Denied { get; } = [];
        public List<SecurityRoleChange> Roles { get; } = [];
        public List<SecurityAuditFact> Transfers { get; } = [];
        public List<SecurityAuditFact> Restored { get; } = [];
        public List<SecuritySupportAction> Support { get; } = [];
        public List<(string Signal, DateTime Since, int Minimum)> Calls { get; } = [];

        public Task<IReadOnlyList<SecuritySubjectCount>> FailedSignInsByAccountAsync(
            DateTime sinceUtc,
            int minimum,
            CancellationToken ct
        ) => Track("account", sinceUtc, minimum, ByAccount);

        public Task<IReadOnlyList<SecuritySubjectCount>> FailedSignInsByIpAsync(
            DateTime sinceUtc,
            int minimum,
            CancellationToken ct
        ) => Track("ip", sinceUtc, minimum, ByIp);

        public Task<IReadOnlyList<SecuritySubjectCount>> AccessDeniedByUserAsync(
            DateTime sinceUtc,
            int minimum,
            CancellationToken ct
        ) => Track("denied", sinceUtc, minimum, Denied);

        public Task<IReadOnlyList<SecurityRoleChange>> RoleChangesAsync(DateTime sinceUtc, CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<SecurityRoleChange>>(Roles);

        public Task<IReadOnlyList<SecurityAuditFact>> OwnershipTransfersAcceptedAsync(
            DateTime sinceUtc,
            CancellationToken ct
        ) => Task.FromResult<IReadOnlyList<SecurityAuditFact>>(Transfers);

        public Task<IReadOnlyList<SecurityAuditFact>> AdminsRestoredAsync(DateTime sinceUtc, CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<SecurityAuditFact>>(Restored);

        public Task<IReadOnlyList<SecuritySupportAction>> SupportActionsAsync(
            DateTime sinceUtc,
            CancellationToken ct
        ) => Task.FromResult<IReadOnlyList<SecuritySupportAction>>(Support);

        private Task<IReadOnlyList<SecuritySubjectCount>> Track(
            string signal,
            DateTime since,
            int minimum,
            List<SecuritySubjectCount> rows
        )
        {
            Calls.Add((signal, since, minimum));
            return Task.FromResult<IReadOnlyList<SecuritySubjectCount>>(rows);
        }
    }

    private sealed class FakeStore : ISecurityAlertStore
    {
        public List<PlatformSecurityAlert> Alerts { get; } = [];

        public Task<SecurityAlertPolicy?> GetPolicyAsync(CancellationToken ct = default) =>
            Task.FromResult<SecurityAlertPolicy?>(null);

        public Task AddPolicyAsync(SecurityAlertPolicy policy, CancellationToken ct = default) => Task.CompletedTask;

        public Task<bool> ExistsAsync(string dedupeKey, CancellationToken ct = default) =>
            Task.FromResult(Alerts.Any(alert => alert.DedupeKey == dedupeKey));

        public Task<bool> RaisedSinceAsync(
            string kind,
            string subjectKey,
            DateTime sinceUtc,
            CancellationToken ct = default
        ) =>
            Task.FromResult(
                Alerts.Any(alert =>
                    alert.Kind == kind && alert.SubjectKey == subjectKey && alert.DetectedAtUtc >= sinceUtc
                )
            );

        public Task AddAsync(PlatformSecurityAlert alert, CancellationToken ct = default)
        {
            Alerts.Add(alert);
            return Task.CompletedTask;
        }

        public Task<PagedResult<PlatformSecurityAlert>> ListAsync(
            string? kind,
            DateTime fromUtc,
            DateTime toUtc,
            int page,
            int size,
            CancellationToken ct = default
        ) => throw new NotImplementedException();
    }

    [Fact]
    public async Task Detect_reads_each_counter_with_the_policy_window_and_threshold()
    {
        var policy = SecurityAlertPolicy.CreateDefault(Now);
        var signals = new FakeSignals();
        var user = Guid.NewGuid();
        signals.ByAccount.Add(new SecuritySubjectCount(Office, user, null, 12));
        signals.ByIp.Add(new SecuritySubjectCount(null, null, "203.0.113.9", 31));
        signals.Denied.Add(new SecuritySubjectCount(Office, user, null, 40));

        var found = await SecurityAlertSweep.DetectAsync(policy, signals, Now, CancellationToken.None);

        Assert.Contains(("account", Now.AddMinutes(-15), 10), signals.Calls);
        Assert.Contains(("ip", Now.AddMinutes(-15), 30), signals.Calls);
        Assert.Contains(("denied", Now.AddMinutes(-10), 30), signals.Calls);
        Assert.Contains(
            found,
            c =>
                c is { Kind: SecurityAlertKind.FailedLoginsByAccount, Count: 12, WindowMinutes: 15 }
                && c.SubjectUserId == user
        );
        Assert.Contains(found, c => c is { Kind: SecurityAlertKind.FailedLoginsByIp, SubjectIp: "203.0.113.9" });
        Assert.Contains(found, c => c is { Kind: SecurityAlertKind.AccessDeniedByUser, Count: 40, WindowMinutes: 10 });
    }

    [Fact]
    public async Task Detect_turns_privileged_grants_owner_changes_and_support_actions_into_alerts()
    {
        var policy = SecurityAlertPolicy.CreateDefault(Now);
        var signals = new FakeSignals();
        var promoted = new SecurityRoleChange(
            Guid.NewGuid(),
            Office,
            Guid.NewGuid(),
            [Role.SystemTenantAdmin],
            [Role.SystemEmployee]
        );
        var unchanged = new SecurityRoleChange(
            Guid.NewGuid(),
            Office,
            Guid.NewGuid(),
            [Role.SystemTenantAdmin],
            [Role.SystemTenantAdmin]
        );
        var platformOwner = new SecurityRoleChange(
            Guid.NewGuid(),
            PlatformTenant.Id,
            Guid.NewGuid(),
            [Role.SystemPlatformOwner],
            null
        );
        signals.Roles.AddRange([promoted, unchanged, platformOwner]);
        var transfer = new SecurityAuditFact(Guid.NewGuid(), Office, Guid.NewGuid());
        signals.Transfers.Add(transfer);
        var restored = new SecurityAuditFact(Guid.NewGuid(), Office, Guid.NewGuid());
        signals.Restored.Add(restored);
        var requested = new SecuritySupportAction(
            Guid.NewGuid(),
            Office,
            Guid.NewGuid(),
            nameof(IdentitySupportRequestKind.MfaReset),
            false
        );
        var applied = requested with { RequestId = Guid.NewGuid(), Applied = true };
        signals.Support.AddRange([requested, applied]);

        var found = await SecurityAlertSweep.DetectAsync(policy, signals, Now, CancellationToken.None);

        Assert.Contains(
            found,
            c => c.Kind == SecurityAlertKind.PrivilegedRoleGranted && c.ReferenceId == promoted.AuditId
        );
        Assert.DoesNotContain(found, c => c.ReferenceId == unchanged.AuditId);
        Assert.Contains(found, c => c.Kind == SecurityAlertKind.OwnerChanged && c.ReferenceId == platformOwner.AuditId);
        Assert.Contains(found, c => c.Kind == SecurityAlertKind.OwnerChanged && c.ReferenceId == transfer.AuditId);
        Assert.Contains(
            found,
            c => c.Kind == SecurityAlertKind.PrivilegedRoleGranted && c.ReferenceId == restored.AuditId
        );
        Assert.Contains(
            found,
            c => c.Kind == SecurityAlertKind.SupportActionRequested && c.ReferenceId == requested.RequestId
        );
        Assert.Contains(
            found,
            c => c.Kind == SecurityAlertKind.SupportActionApplied && c.ReferenceId == applied.RequestId
        );
    }

    [Fact]
    public async Task Detect_skips_privileged_and_support_alerts_when_turned_off()
    {
        var policy = SecurityAlertPolicy.CreateDefault(Now);
        policy.Change(
            policy.Thresholds with
            {
                AlertOnPrivilegedChanges = false,
                AlertOnSupportActions = false,
            },
            "Quiet during migration",
            Guid.NewGuid(),
            Now
        );
        var signals = new FakeSignals();
        signals.Roles.Add(
            new SecurityRoleChange(Guid.NewGuid(), Office, Guid.NewGuid(), [Role.SystemTenantAdmin], null)
        );
        signals.Support.Add(new SecuritySupportAction(Guid.NewGuid(), Office, Guid.NewGuid(), "MfaReset", true));

        var found = await SecurityAlertSweep.DetectAsync(policy, signals, Now, CancellationToken.None);

        Assert.Empty(found);
    }

    [Fact]
    public async Task Raise_saves_the_alert_and_publishes_one_notice_with_the_ip_masked()
    {
        var store = new FakeStore();
        var bus = new FakeMessageBus();
        var candidate = new SecurityAlertCandidate(
            SecurityAlertKind.FailedLoginsByIp,
            null,
            null,
            "203.0.113.9",
            31,
            15
        );

        var raised = await SecurityAlertSweep.RaiseAsync(candidate, Now, store, bus, "corr", CancellationToken.None);
        var again = await SecurityAlertSweep.RaiseAsync(
            candidate with
            {
                Count = 45,
            },
            Now.AddMinutes(5),
            store,
            bus,
            "corr",
            CancellationToken.None
        );

        Assert.True(raised);
        Assert.False(again);
        var alert = Assert.Single(store.Alerts);
        var notice = Assert.IsType<PlatformSecurityAlertRaisedIntegrationEvent>(Assert.Single(bus.Published));
        Assert.Equal(alert.Id, notice.AlertId);
        Assert.Equal(PlatformTenant.Id, notice.TenantId);
        Assert.Equal(SecurityAlertKind.FailedLoginsByIp, notice.Kind);
        Assert.NotEqual("203.0.113.9", notice.MaskedIp);
        Assert.NotNull(notice.MaskedIp);
        Assert.Equal(31, notice.Count);
        Assert.Equal("corr", notice.CorrelationId);
    }

    [Fact]
    public async Task Raise_alerts_again_after_the_window_has_passed()
    {
        var store = new FakeStore();
        var bus = new FakeMessageBus();
        var candidate = new SecurityAlertCandidate(
            SecurityAlertKind.AccessDeniedByUser,
            Office,
            Guid.NewGuid(),
            null,
            31,
            10
        );

        await SecurityAlertSweep.RaiseAsync(candidate, Now, store, bus, "c", CancellationToken.None);
        var later = await SecurityAlertSweep.RaiseAsync(
            candidate,
            Now.AddMinutes(11),
            store,
            bus,
            "c",
            CancellationToken.None
        );

        Assert.True(later);
        Assert.Equal(2, store.Alerts.Count);
    }
}

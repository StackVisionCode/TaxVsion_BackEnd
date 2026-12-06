using BuildingBlocks.Tenancy;
using TaxVision.Tenant.Domain;
using TaxVision.Tenant.Domain.Enums;
using TaxVision.Tenant.Domain.Events;
using TenantEntity = TaxVision.Tenant.Domain.Tenant;

namespace TaxVision.Tenant.Tests.Domain;

/// <summary>V2-F5-L01: el cambio de estado desde la consola exige motivo y versión, y deja historial en el agregado.</summary>
public sealed class TenantTests
{
    private static readonly DateTime Now = new(2026, 12, 4, 15, 0, 0, DateTimeKind.Utc);
    private static readonly Guid Operator = Guid.Parse("7a1d2c3b-4e5f-4a6b-8c7d-9e0f1a2b3c4d");
    private const string Reason = "Owner asked to pause the office during an audit.";

    [Fact]
    public void Status_change_requires_reason_and_records_history()
    {
        var tenant = NewTenant();

        var missing = tenant.ChangeStatus(
            EnumTenantStatus.TenantStatus.Suspended,
            "short",
            null,
            Operator,
            tenant.Version,
            Now
        );
        Assert.True(missing.IsFailure);
        Assert.Equal("Platform.ReasonInvalid", missing.Error.Code);
        Assert.Empty(tenant.StatusChanges);

        var result = tenant.ChangeStatus(
            EnumTenantStatus.TenantStatus.Suspended,
            Reason,
            "TCK-1042",
            Operator,
            tenant.Version,
            Now,
            "owner_request"
        );

        Assert.True(result.IsSuccess);
        Assert.Equal(EnumTenantStatus.TenantStatus.Suspended, tenant.Status);
        var change = Assert.Single(tenant.StatusChanges);
        Assert.Equal(EnumTenantStatus.TenantStatus.Active, change.FromStatus);
        Assert.Equal(EnumTenantStatus.TenantStatus.Suspended, change.ToStatus);
        Assert.Equal(Reason, change.Reason);
        Assert.Equal("owner_request", change.ReasonCode);
        Assert.Equal("TCK-1042", change.TicketId);
        Assert.Equal(Operator, change.ChangedByUserId);
        Assert.Equal(Now, change.ChangedAtUtc);
        Assert.Equal(tenant.Version, change.TenantVersion);
        var raised = Assert.IsType<TenantStatusChangedDomainEvent>(Assert.Single(tenant.DomainEvents));
        Assert.Equal("owner_request", raised.ReasonCode);
    }

    [Fact]
    public void Stale_version_is_rejected()
    {
        var tenant = NewTenant();
        var staleVersion = tenant.Version;
        tenant.Rename("Acme Tax Group", Now);

        var result = tenant.ChangeStatus(
            EnumTenantStatus.TenantStatus.Suspended,
            Reason,
            null,
            Operator,
            staleVersion,
            Now
        );

        Assert.True(result.IsFailure);
        Assert.Equal("Tenant.VersionConflict", result.Error.Code);
        Assert.Equal(EnumTenantStatus.TenantStatus.Active, tenant.Status);
        Assert.Empty(tenant.StatusChanges);
    }

    [Fact]
    public void Platform_tenant_cannot_change_status()
    {
        var tenant = NewTenant();
        typeof(TenantEntity).GetProperty(nameof(TenantEntity.Kind))!.SetValue(tenant, TenantKind.Platform);

        var result = tenant.ChangeStatus(
            EnumTenantStatus.TenantStatus.Suspended,
            Reason,
            null,
            Operator,
            tenant.Version,
            Now
        );

        Assert.True(result.IsFailure);
        Assert.Equal("Tenant.PlatformProtected", result.Error.Code);
        Assert.Empty(tenant.StatusChanges);
    }

    [Fact]
    public void Same_status_is_rejected_without_history()
    {
        var tenant = NewTenant();

        var result = tenant.ChangeStatus(EnumTenantStatus.TenantStatus.Active, Reason, null, Operator, 0, Now);

        Assert.True(result.IsFailure);
        Assert.Equal("Tenant.StatusUnchanged", result.Error.Code);
        Assert.Empty(tenant.StatusChanges);
    }

    // El PATCH viejo (hasta V2-F9-L03): motivo opcional, pero el cambio real también queda en el historial.
    [Fact]
    public void Legacy_change_records_history_with_optional_reason()
    {
        var tenant = NewTenant();

        Assert.True(tenant.ChangeStatus(EnumTenantStatus.TenantStatus.Suspended, null, Operator, Now).IsSuccess);
        Assert.True(tenant.ChangeStatus(EnumTenantStatus.TenantStatus.Suspended, null, Operator, Now).IsSuccess);

        var change = Assert.Single(tenant.StatusChanges);
        Assert.Null(change.Reason);
        Assert.Equal(Operator, change.ChangedByUserId);
        Assert.True(tenant.ChangeStatus(EnumTenantStatus.TenantStatus.Active, "bad", Operator, Now).IsFailure);
    }

    // V2-F5-L09: al cerrar, el agregado fija la ventana de exportación (90 días) y la purga (12 meses).
    [Fact]
    public void Closing_schedules_export_window_and_purge()
    {
        var tenant = NewTenant();

        var result = tenant.Close(Reason, "owner_request", "TCK-77", Operator, tenant.Version, Now);

        Assert.True(result.IsSuccess);
        Assert.Equal(EnumTenantStatus.TenantStatus.Closed, tenant.Status);
        Assert.Equal(Now, tenant.ClosedAtUtc);
        Assert.Equal(Now.AddDays(90), tenant.ExportWindowEndsAtUtc);
        Assert.Equal(Now.AddMonths(12), tenant.PurgeScheduledAtUtc);
        var change = Assert.Single(tenant.StatusChanges);
        Assert.Equal(EnumTenantStatus.TenantStatus.Closed, change.ToStatus);
        Assert.Equal("TCK-77", change.TicketId);
        var raised = Assert.IsType<TenantStatusChangedDomainEvent>(Assert.Single(tenant.DomainEvents));
        Assert.Equal(Now.AddDays(90), raised.ExportWindowEndsAtUtc);
        Assert.False(raised.IsActive);

        var again = tenant.Close(Reason, null, null, Operator, tenant.Version, Now.AddDays(1));
        Assert.True(again.IsFailure);
        Assert.Equal(Now, tenant.ClosedAtUtc);
    }

    [Fact]
    public void Closing_requires_a_reason()
    {
        var tenant = NewTenant();

        var result = tenant.Close("short", null, null, Operator, tenant.Version, Now);

        Assert.True(result.IsFailure);
        Assert.Null(tenant.ClosedAtUtc);
        Assert.Equal(EnumTenantStatus.TenantStatus.Active, tenant.Status);
    }

    [Fact]
    public void Purge_can_be_postponed_with_reason()
    {
        var tenant = NewTenant();
        tenant.Close(Reason, null, null, Operator, tenant.Version, Now);
        var later = Now.AddMonths(18);

        var missing = tenant.PostponePurge(later, "short", Operator, tenant.Version, Now.AddDays(5));
        Assert.True(missing.IsFailure);
        Assert.Equal(Now.AddMonths(12), tenant.PurgeScheduledAtUtc);

        var earlier = tenant.PostponePurge(Now.AddMonths(6), Reason, Operator, tenant.Version, Now.AddDays(5));
        Assert.True(earlier.IsFailure);
        Assert.Equal("Tenant.PurgePostponeInvalid", earlier.Error.Code);

        var version = tenant.Version;
        var result = tenant.PostponePurge(later, "Legal hold requested by the IRS.", Operator, version, Now.AddDays(5));

        Assert.True(result.IsSuccess);
        Assert.Equal(later, tenant.PurgeScheduledAtUtc);
        Assert.Equal("Legal hold requested by the IRS.", tenant.PurgeHoldReason);
        Assert.Equal(Operator, tenant.PurgePostponedByUserId);
        Assert.Equal(Now.AddDays(90), tenant.ExportWindowEndsAtUtc);
        Assert.True(tenant.Version > version);
    }

    [Fact]
    public void Open_office_cannot_postpone_purge()
    {
        var tenant = NewTenant();

        var result = tenant.PostponePurge(Now.AddMonths(18), Reason, Operator, tenant.Version, Now);

        Assert.True(result.IsFailure);
        Assert.Equal("Tenant.NotClosed", result.Error.Code);
    }

    // Avisos: 30 días antes, el día de la purga y, al vencer, la solicitud; cada uno una sola vez.
    [Fact]
    public void Retention_steps_follow_the_calendar()
    {
        var tenant = NewTenant();
        tenant.Close(Reason, null, null, Operator, tenant.Version, Now);
        var purgeAt = tenant.PurgeScheduledAtUtc!.Value;

        Assert.Equal(TenantRetentionStep.None, tenant.AdvanceRetention(purgeAt.AddDays(-31)));
        Assert.Equal(TenantRetentionStep.UpcomingNotice, tenant.AdvanceRetention(purgeAt.AddDays(-30)));
        Assert.Equal(TenantRetentionStep.None, tenant.AdvanceRetention(purgeAt.AddDays(-29)));
        Assert.Equal(TenantRetentionStep.PurgeDayNotice, tenant.AdvanceRetention(purgeAt.Date.AddMinutes(1)));
        Assert.Equal(TenantRetentionStep.None, tenant.AdvanceRetention(purgeAt.AddMinutes(-1)));
        Assert.Null(tenant.PurgeRequestedAtUtc);

        var version = tenant.Version;
        Assert.Equal(TenantRetentionStep.PurgeRequest, tenant.AdvanceRetention(purgeAt));
        Assert.Equal(purgeAt, tenant.PurgeRequestedAtUtc);
        Assert.True(tenant.Version > version);
        Assert.Equal(TenantRetentionStep.None, tenant.AdvanceRetention(purgeAt.AddDays(1)));
        Assert.True(tenant.PostponePurge(purgeAt.AddMonths(6), Reason, Operator, tenant.Version, purgeAt).IsFailure);
    }

    private static TenantEntity NewTenant() =>
        TenantEntity.Create("Acme Tax", "acme-tax", "Etc/UTC", Now.AddDays(-30)).Value;
}

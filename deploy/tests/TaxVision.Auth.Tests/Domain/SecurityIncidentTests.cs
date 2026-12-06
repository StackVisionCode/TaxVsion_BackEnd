using BuildingBlocks.Tenancy;
using TaxVision.Auth.Domain.Platform;
using TaxVision.Auth.Domain.Platform.Events;

namespace TaxVision.Auth.Tests.Domain;

/// <summary>
/// V2-F3-L07 (DV2-22): registro de incidentes de seguridad. Solo conteos por estado, oficinas de cliente, transiciones
/// Open → Contained → Notifying → Closed, plazos de la FTC derivados y un incidente cerrado que ya no cambia.
/// </summary>
public sealed class SecurityIncidentTests
{
    internal static readonly DateTime Now = new(2026, 12, 3, 15, 0, 0, DateTimeKind.Utc);
    internal static readonly Guid Operator = Guid.Parse("7a1d2e3f-4b5c-4d6e-8f90-a1b2c3d4e5f8");
    internal static readonly Guid OfficeA = Guid.Parse("30000000-0000-0000-0000-0000000000a1");
    internal static readonly Guid OfficeB = Guid.Parse("30000000-0000-0000-0000-0000000000b2");
    internal const string Summary = "Contained the leaked key and notified both offices.";

    [Fact]
    public void Cannot_close_without_summary()
    {
        var incident = Notifying(Office(OfficeA, ("CA", 10)));
        Assert.True(incident.RequestOfficeNotices(Now).IsSuccess);

        Assert.Equal(SecurityIncidentErrors.InvalidSummary, incident.Close(null, Operator, Now).Error);
        Assert.Equal(SecurityIncidentErrors.InvalidSummary, incident.Close("Too short", Operator, Now).Error);
        Assert.Equal(SecurityIncidentErrors.InvalidSummary, incident.Close(new string('x', 2001), Operator, Now).Error);
        Assert.Equal(SecurityIncidentStatus.Notifying, incident.Status);
    }

    [Fact]
    public void Cannot_close_with_offices_pending()
    {
        var incident = Notifying(Office(OfficeA, ("CA", 10)));

        Assert.Equal(SecurityIncidentErrors.OfficesPending, incident.Close(Summary, Operator, Now).Error);
    }

    [Fact]
    public void An_office_with_a_no_notice_reason_does_not_block_closing()
    {
        var incident = Notifying(
            Office(OfficeA, ("CA", 10)) with
            {
                NoNoticeReason = "Only test records were exposed.",
            }
        );

        Assert.True(incident.Close(Summary, Operator, Now).IsSuccess);
        Assert.Equal(SecurityIncidentStatus.Closed, incident.Status);
        Assert.Equal(Now, incident.ClosedAtUtc);
        Assert.Equal(Summary, incident.ClosingSummary);
    }

    [Fact]
    public void Rejects_platform_tenant_as_affected_office()
    {
        var incident = Recorded();

        var platform = incident.UpdateScope(
            [new AffectedOfficeInput(PlatformTenant.Id, TenantKind.Platform, Counts(("CA", 1)))],
            Now
        );
        var platformKind = incident.UpdateScope(
            [new AffectedOfficeInput(OfficeA, TenantKind.Platform, Counts(("CA", 1)))],
            Now
        );
        var unknown = incident.UpdateScope([new AffectedOfficeInput(OfficeA, null, Counts(("CA", 1)))], Now);

        Assert.Equal(SecurityIncidentErrors.OfficeNotCustomer, platform.Error);
        Assert.Equal(SecurityIncidentErrors.OfficeNotCustomer, platformKind.Error);
        Assert.Equal(SecurityIncidentErrors.OfficeNotFound, unknown.Error);
        Assert.Empty(incident.Offices);
    }

    [Fact]
    public void Rejects_invalid_state_codes_and_negative_counts()
    {
        var incident = Recorded();

        Assert.Equal(
            SecurityIncidentErrors.InvalidState,
            incident.UpdateScope([Office(OfficeA, ("XX", 1))], Now).Error
        );
        Assert.Equal(
            SecurityIncidentErrors.InvalidState,
            incident.UpdateScope([Office(OfficeA, ("California", 1))], Now).Error
        );
        Assert.Equal(
            SecurityIncidentErrors.InvalidCount,
            incident.UpdateScope([Office(OfficeA, ("CA", -1))], Now).Error
        );
        Assert.Empty(incident.Offices);

        Assert.True(incident.UpdateScope([Office(OfficeA, ("ca", 3), ("TX", 0))], Now).IsSuccess);
        var office = Assert.Single(incident.Offices);
        Assert.Equal(3, office.AffectedByState.Counts["CA"]);
        Assert.Equal(3, office.AffectedByState.Total);
    }

    [Fact]
    public void Rejects_the_same_office_twice()
    {
        var incident = Recorded();

        var result = incident.UpdateScope([Office(OfficeA, ("CA", 1)), Office(OfficeA, ("TX", 1))], Now);

        Assert.Equal(SecurityIncidentErrors.DuplicateOffice, result.Error);
    }

    [Fact]
    public void Ftc_notice_required_when_not_encrypted_and_500_or_more()
    {
        Assert.False(WithScope(SecurityIncidentDataEncryption.NotEncrypted, 499).FtcNoticeRequired);
        Assert.True(WithScope(SecurityIncidentDataEncryption.NotEncrypted, 500).FtcNoticeRequired);
        Assert.True(WithScope(SecurityIncidentDataEncryption.KeyCompromised, 600).FtcNoticeRequired);
        Assert.False(WithScope(SecurityIncidentDataEncryption.Encrypted, 600).FtcNoticeRequired);

        // El umbral es por incidente: suma todas las oficinas.
        var split = Recorded(SecurityIncidentDataEncryption.NotEncrypted);
        Assert.True(
            split.UpdateScope([Office(OfficeA, ("CA", 300)), Office(OfficeB, ("TX", 150), ("NY", 50))], Now).IsSuccess
        );
        Assert.Equal(500, split.TotalAffected);
        Assert.True(split.FtcNoticeRequired);
    }

    [Fact]
    public void Ftc_deadline_is_30_days_after_discovery()
    {
        var discovered = new DateTime(2026, 11, 20, 8, 30, 0, DateTimeKind.Utc);
        var incident = SecurityIncident
            .Record(
                "Exposed backup bucket",
                discovered,
                SecurityIncidentSeverity.High,
                SecurityIncidentDataEncryption.NotEncrypted,
                Operator,
                Now
            )
            .Value;

        Assert.Equal(discovered.AddDays(30), incident.FtcDeadlineUtc);
    }

    [Fact]
    public void Closed_incident_cannot_change()
    {
        var incident = Notifying(Office(OfficeA, ("CA", 10)));
        Assert.True(incident.RequestOfficeNotices(Now).IsSuccess);
        Assert.True(incident.Close(Summary, Operator, Now).IsSuccess);
        incident.ClearDomainEvents();

        Assert.Equal(SecurityIncidentErrors.Closed, incident.UpdateScope([Office(OfficeB, ("TX", 1))], Now).Error);
        Assert.Equal(SecurityIncidentErrors.Closed, incident.ChangeStatus(SecurityIncidentStatus.Contained, Now).Error);
        Assert.Equal(SecurityIncidentErrors.Closed, incident.RequestOfficeNotices(Now).Error);
        Assert.Equal(
            SecurityIncidentErrors.Closed,
            incident.RecordNotice(SecurityIncidentNoticeKind.Ftc, Now, "FTC-1", null, Operator, Now).Error
        );
        Assert.Equal(SecurityIncidentErrors.Closed, incident.Close(Summary, Operator, Now).Error);
        Assert.Empty(incident.DomainEvents);
        Assert.Single(incident.Offices);
    }

    [Fact]
    public void Transitions_follow_open_contained_notifying_closed()
    {
        var incident = Recorded();

        Assert.Equal(
            SecurityIncidentErrors.InvalidTransition,
            incident.ChangeStatus(SecurityIncidentStatus.Notifying, Now).Error
        );
        Assert.Equal(
            SecurityIncidentErrors.InvalidTransition,
            incident.ChangeStatus(SecurityIncidentStatus.Closed, Now).Error
        );
        Assert.Equal(SecurityIncidentErrors.InvalidTransition, incident.Close(Summary, Operator, Now).Error);
        Assert.True(incident.ChangeStatus(SecurityIncidentStatus.Contained, Now).IsSuccess);

        // Notifying exige al menos una oficina.
        Assert.Equal(
            SecurityIncidentErrors.OfficesRequired,
            incident.ChangeStatus(SecurityIncidentStatus.Notifying, Now).Error
        );
        Assert.True(incident.UpdateScope([Office(OfficeA, ("CA", 1))], Now).IsSuccess);
        Assert.True(incident.ChangeStatus(SecurityIncidentStatus.Notifying, Now).IsSuccess);
        Assert.Equal(
            SecurityIncidentErrors.InvalidTransition,
            incident.ChangeStatus(SecurityIncidentStatus.Open, Now).Error
        );
    }

    [Fact]
    public void Office_notices_mark_pending_offices_once_and_raise_one_event_each()
    {
        var incident = Notifying(
            Office(OfficeA, ("CA", 7)),
            Office(OfficeB, ("TX", 2)) with
            {
                NoNoticeReason = "The office was already told by phone.",
            }
        );

        var requested = incident.RequestOfficeNotices(Now);

        Assert.True(requested.IsSuccess);
        Assert.Equal([OfficeA], requested.Value.Select(office => office.OfficeTenantId));
        var raised = Assert.Single(incident.DomainEvents.OfType<SecurityIncidentOfficeNoticeRequested>());
        Assert.Equal(OfficeA, raised.OfficeTenantId);
        Assert.Equal(7, raised.AffectedCount);
        Assert.Equal(SecurityIncidentErrors.NoOfficesPending, incident.RequestOfficeNotices(Now).Error);
    }

    [Fact]
    public void A_notified_office_cannot_leave_the_scope()
    {
        var incident = Notifying(Office(OfficeA, ("CA", 7)), Office(OfficeB, ("TX", 2)));
        Assert.True(incident.RequestOfficeNotices(Now).IsSuccess);

        var result = incident.UpdateScope([Office(OfficeB, ("TX", 2))], Now);

        Assert.Equal(SecurityIncidentErrors.NotifiedOfficeCannotBeRemoved, result.Error);
        Assert.Equal(2, incident.Offices.Count);
    }

    [Fact]
    public void Office_notice_must_name_an_affected_office()
    {
        var incident = Notifying(Office(OfficeA, ("CA", 7)));

        Assert.Equal(
            SecurityIncidentErrors.OfficeNotInScope,
            incident.RecordNotice(SecurityIncidentNoticeKind.Office, Now, null, OfficeB, Operator, Now).Error
        );
        Assert.Equal(
            SecurityIncidentErrors.InvalidNoticeDate,
            incident.RecordNotice(SecurityIncidentNoticeKind.Ftc, Now.AddHours(1), null, null, Operator, Now).Error
        );
        Assert.True(
            incident.RecordNotice(SecurityIncidentNoticeKind.Office, Now, "CALL-7", OfficeA, Operator, Now).IsSuccess
        );
        Assert.Single(incident.Notices);
    }

    [Fact]
    public void Is_open_for_an_affected_office_until_closed()
    {
        var incident = Notifying(Office(OfficeA, ("CA", 7)));

        Assert.True(incident.IsOpenForOffice(OfficeA));
        Assert.False(incident.IsOpenForOffice(OfficeB));

        Assert.True(incident.RequestOfficeNotices(Now).IsSuccess);
        Assert.True(incident.Close(Summary, Operator, Now).IsSuccess);
        Assert.False(incident.IsOpenForOffice(OfficeA));
    }

    [Fact]
    public void Record_validates_title_and_discovery()
    {
        Assert.Equal(
            SecurityIncidentErrors.InvalidTitle,
            SecurityIncident
                .Record(
                    "Leak",
                    Now,
                    SecurityIncidentSeverity.Low,
                    SecurityIncidentDataEncryption.Encrypted,
                    Operator,
                    Now
                )
                .Error
        );
        Assert.Equal(
            SecurityIncidentErrors.DiscoveredInFuture,
            SecurityIncident
                .Record(
                    "Exposed backup bucket",
                    Now.AddMinutes(10),
                    SecurityIncidentSeverity.Low,
                    SecurityIncidentDataEncryption.Encrypted,
                    Operator,
                    Now
                )
                .Error
        );

        var recorded = Recorded();
        Assert.Equal(PlatformTenant.Id, recorded.TenantId);
        Assert.Equal(SecurityIncidentStatus.Open, recorded.Status);
    }

    internal static SecurityIncident Recorded(
        SecurityIncidentDataEncryption encryption = SecurityIncidentDataEncryption.NotEncrypted
    ) =>
        SecurityIncident
            .Record("Exposed backup bucket", Now.AddDays(-2), SecurityIncidentSeverity.High, encryption, Operator, Now)
            .Value;

    internal static SecurityIncident Notifying(params AffectedOfficeInput[] offices)
    {
        var incident = Recorded();
        Assert.True(incident.UpdateScope(offices, Now).IsSuccess);
        Assert.True(incident.ChangeStatus(SecurityIncidentStatus.Contained, Now).IsSuccess);
        Assert.True(incident.ChangeStatus(SecurityIncidentStatus.Notifying, Now).IsSuccess);
        return incident;
    }

    internal static AffectedOfficeInput Office(Guid tenantId, params (string State, int Count)[] counts) =>
        new(tenantId, TenantKind.Customer, Counts(counts));

    private static SecurityIncident WithScope(SecurityIncidentDataEncryption encryption, int affected)
    {
        var incident = Recorded(encryption);
        Assert.True(incident.UpdateScope([Office(OfficeA, ("CA", affected))], Now).IsSuccess);
        return incident;
    }

    private static Dictionary<string, int> Counts(params (string State, int Count)[] counts) =>
        counts.ToDictionary(c => c.State, c => c.Count);
}
